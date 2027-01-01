using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShouTech.App.Configuration;
using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.App.ViewModels;
using ShouTech.App.Views.Modules;
using WpfApp = System.Windows.Application;

using ShouTech.Domain;
namespace ShouTech.App.Views
{
    public partial class MWin : RibbonWindow
    {
        private string _currentTab = string.Empty;
        private static readonly string[] SearchLanguages = { "en", "ar", "fr", "tr" };

        private CoaWin? _coaWindow;
        private DatWin? _datWindow;
        private BkpWin? _bkpWindow;

        private bool _isClosing;
        private List<QuickAccessEntry>? _quickAccessEntries;
        private List<Button>? _quickAccessPinned;

        private const string RecycleBinLeftPrefKey = "FloatingLeftV3";
        private const string RecycleBinTopPrefKey = "FloatingTopV3";
        private Point _recycleBinDragOrigin;
        private Point _recycleBinPositionOrigin;
        private bool _recycleBinDragging;
        private bool _suppressRecycleBinClick;
        // Preferred (persisted) position. Resizing or minimizing the
        // main window only clamps the displayed position; it never
        // overwrites the preferred one, so restoring the window
        // returns the bin to exactly where the user left it.
        private double? _recycleBinPreferredLeft;
        private double? _recycleBinPreferredTop;
        // True only after the user drags the bin (or a V3 saved
        // position is restored). A default-placed bin re-mirrors
        // to the opposite-language side on language change.
        private bool _recycleBinUserMoved;
        private bool _recycleBinRefreshRunning;
        private bool _recycleBinRefreshQueued;
        private DateTime _recycleBinBadgeAt = DateTime.MinValue;
        private DependencyPropertyDescriptor? _ribbonDropDownDescriptor;

        public MWin()
        {
            DataContext = new MainShVM(this);

            try
            {
                InitializeComponent();
                PreviewKeyDown += OnHelpPreviewKeyDown;
                VisuId.ApplyWindow(this);
                Win11Chrome.Apply(this);
                ApplyUiDirection();
                Loaded += (_, _) => RestoreRecycleBinPosition();
                Activated += (_, _) => _ = RefreshRecycleBinBadgeAsync();
                Loaded += (_, _) =>
                    Dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                        new Action(() =>
                        {
                            ClearRibbonSelection();
                            CollapseRibbonCaptionRow();
                        }));
                Loaded += (_, _) => ApplyShellBehaviorPreferences();
                Loaded += async (_, _) => await RefreshCompanyShellStateAsync();
                Activated += async (_, _) => await RefreshCompanyShellStateAsync();
                // Background loops start only after the shell is
                // interactive (Man live 2026-12-31: main window
                // frozen immediately after login — cannot move,
                // minimize or close). Their first tick queries the
                // company database / dispatches messages at once;
                // that work must never contend with first paint.
                Loaded += (_, _) =>
                    Dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                        new Action(() =>
                        {
                            StartupTiming.Mark("MWin.BackgroundLoopsStart");
                            RptSch.StartLoop();
                            MsgSvc.StartLoop();
                        }));
                if (RibbonControl != null)
                {
                    RibbonControl.Loaded += (_, _) => CollapseRibbonCaptionRow();
                    RibbonControl.SizeChanged += (_, _) => CollapseRibbonCaptionRow();
                    RibbonControl.PreviewMouseLeftButtonUp += (_, _) =>
                        Dispatcher.BeginInvoke(
                            System.Windows.Threading.DispatcherPriority.Loaded,
                            new Action(FlattenRibbonChrome));
                    // Man 2026-12-30/31: a ribbon command's window
                    // must not open behind the ribbon dropdown, and
                    // the dropdown must never float above another
                    // program (owner photo: ShouTech ribbon over
                    // Phenix). WindowActivator closes it before
                    // showing; this covers direct-Show/external-tool
                    // paths synchronously in the same input cycle.
                    RibbonControl.AddHandler(
                        RibbonButton.ClickEvent,
                        new RoutedEventHandler((_, _) =>
                            CloseRibbonDropDown()),
                        handledEventsToo: true);
                    // Normal Windows z-order: switching to another
                    // program deactivates this window and the
                    // drop-down closes at once; it is never Topmost
                    // across applications.
                    Deactivated += (_, _) => CloseRibbonDropDown();
                    // Owner rules 2026-12-10/31: an opened ribbon
                    // menu must not cover the clock, and the clock
                    // is fixed below the expanded ribbon so it
                    // never jumps when a menu opens or hides. This
                    // handler only raises the clearance if a taller
                    // menu is measured; closing moves nothing.
                    _ribbonDropDownDescriptor =
                        DependencyPropertyDescriptor.FromProperty(
                            Ribbon.IsDropDownOpenProperty, typeof(Ribbon));
                    _ribbonDropDownDescriptor?.AddValueChanged(
                        RibbonControl, OnRibbonDropDownChanged);
                }
                _ = RefreshRecycleBinBadgeAsync();

                SourceInitialized += OnSourceInitialized;

                ApplyWindowPreferences();

                if (DataContext is MainShVM viewModel)
                {
                    viewModel.DockedWindows.CollectionChanged +=
                        OnDockedWindowsChanged;

                    viewModel.RequestOpenItemCard +=
                        OnRequestOpenItemCard;

                    viewModel.RequestOpenItemGroups +=
                        OnRequestOpenItemGroups;
                }

                SizeChanged += OnMainWindowSizeChanged;

                // Owner defect 2026-12-23: main window size/position
                // must persist. Restore saved geometry (per user/
                // company via WinPref scope); first run maximized.
                if (!WinPref.RestoreGeometry(this, "MWin"))
                    WindowState = WindowState.Maximized;

                ApplyUiDirection();
                RefreshLocalizedText();

                // Apply language direction safely.
                try
                {
                    LangDirSv.ApplyToWindow(this, ShellContext.LanguageCode);
                }
                catch (Exception exL73)
                {
                    AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL73, "MWin.xaml.MWin");
                    // Non-fatal.
                }

                // Apply localization keys to ribbon/menu.
                try
                {
                    UiLoczr.ApplyToWindow(this);
                }
                catch (Exception exL83)
                {
                    AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL83, "MWin.xaml.MWin");
                    // Non-fatal.
                }

                // Automation names walk the whole ribbon tree;
                // defer past first paint so the window is movable
                // and closable immediately (Man live 2026-12-31).
                Loaded += (_, _) =>
                    Dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                        new Action(() =>
                        {
                            BaseWin.ApplyAutomationNames(this);
                            StartupTiming.Mark("MWin.AutomationNamesDone");
                        }));

                AppServiceHost.Localization.LanguageChanged +=
                    OnLanguageChanged;

                StateChanged += OnWindowStateChanged;

                Closed += (_, _) =>
                {
                    if (RibbonControl != null)
                        _ribbonDropDownDescriptor?.RemoveValueChanged(
                            RibbonControl, OnRibbonDropDownChanged);
                    AppServiceHost.Localization.LanguageChanged -=
                        OnLanguageChanged;

                    if (DataContext is MainShVM vm)
                    {
                        vm.DockedWindows.CollectionChanged -=
                            OnDockedWindowsChanged;

                        vm.RequestOpenItemCard -=
                            OnRequestOpenItemCard;

                        vm.RequestOpenItemGroups -=
                            OnRequestOpenItemGroups;

                        vm.Dispose();
                    }
                };
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.xaml.MWin");
                var message = Loc.Get(
                    "Application.StartupFailed",
                    "The application could not start: {0}")
                    .Replace("{0}", ex.Message, StringComparison.Ordinal);
                DlgSvc.Error(this, message, Loc.Get("Application.Error", "Error"));
            }
        }

        private void OnHelpPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && RibbonControl?.IsDropDownOpen == true)
            {
                CloseRibbonDropDown();
                e.Handled = true;
                return;
            }

            if (e.IsRepeat)
                return;

            var modifiers = Keyboard.Modifiers;
            if ((e.Key == Key.P &&
                (modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) ==
                (ModifierKeys.Control | ModifierKeys.Shift)) ||
                (e.Key == Key.K && modifiers == ModifierKeys.Control))
            {
                e.Handled = true;
                ShowCommandPalette();
                return;
            }

            if (e.Key != Key.F1)
                return;

            e.Handled = true;
            try
            {
                var help = new HelpWin { Owner = this };
                ShouTech.App.Services.WindowActivator.ShowModeless(help, this);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MWin.F1Help");
            }
        }

        // Microsoft-pattern phase (2026-12-09): Business Central
        // Tell Me / Finance Favorites+Recent / Office command search,
        // reviewed in docs/MICROSOFT_UI_2026-12-09.md before building.
        // Original ShouTech surface: every enabled ribbon command is
        // searchable by its title in all four languages plus tab and
        // group, classified Commands/Reports/Settings/Help, with
        // per-company/per-user favorites and recent commands persisted
        // through WinPref. Disabled (permission/license-gated) ribbon
        // commands never appear.
        private sealed class PaletteCommand
        {
            public required string Key { get; init; }
            public required string Title { get; init; }
            public required string Class { get; init; }
            public required string SearchText { get; init; }
            public RibbonButton? Button { get; init; }
            public Action? Action { get; init; }
            public bool IsFavorite { get; set; }
            public override string ToString() => Title;
            public int RecentRank { get; set; } = int.MaxValue;
            public string Section { get; set; } = string.Empty;
            public string Display => string.IsNullOrWhiteSpace(Section)
                ? Title
                : $"{Title} — {Section}";
        }

        private static List<string> LoadCommandKeys(string prefKey)
        {
            var raw = WinPref.LoadValue(RecycleBinPreferenceScope(), prefKey);
            if (string.IsNullOrWhiteSpace(raw))
                return new List<string>();
            return raw.Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length is > 0 and <= 128)
                .Distinct(StringComparer.Ordinal)
                .Take(32)
                .ToList();
        }

        private static void SaveCommandKeys(string prefKey, List<string> keys)
        {
            WinPref.SaveValue(
                RecycleBinPreferenceScope(),
                prefKey,
                string.Join("|", keys.Take(32)));
        }

        private static void RecordRecentCommand(string? key)
        {
            if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
                return;
            try
            {
                var recent = LoadCommandKeys("CommandRecent");
                recent.RemoveAll(x => string.Equals(x, key, StringComparison.Ordinal));
                recent.Insert(0, key);
                SaveCommandKeys("CommandRecent", recent);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, ex, "MWin.RecordRecentCommand");
            }
        }

        private void ShowCommandPalette()
        {
            try
            {
                var commands = new List<PaletteCommand>();
                var seen = new HashSet<string>(StringComparer.Ordinal);

                void Collect(DependencyObject current, string tab, string group)
                {
                    // Hidden groups (admin-only voucher monitor)
                    // never reach the command palette either.
                    if (current is FrameworkElement hidden
                        && hidden.Visibility == Visibility.Collapsed
                        && current is not Ribbon)
                        return;
                    if (current is RibbonTab ribbonTab)
                        tab = ribbonTab.Header?.ToString() ?? tab;
                    if (current is RibbonGroup ribbonGroup)
                    {
                        var groupKey = LocProps.GetKey(ribbonGroup);
                        group = !string.IsNullOrWhiteSpace(groupKey)
                            ? Loc.Get(groupKey, ribbonGroup.Header?.ToString() ?? group)
                            : ribbonGroup.Header?.ToString() ?? group;
                    }

                    if (current is RibbonButton button && button.IsEnabled && button.Visibility == Visibility.Visible)
                    {
                        var key = LocProps.GetKey(button);
                        if (!string.IsNullOrWhiteSpace(key) && seen.Add(key))
                        {
                            var title = Loc.Get(key);
                            if (string.IsNullOrWhiteSpace(title) || title == key)
                                title = AutomationProperties.GetName(button);
                            if (!string.IsNullOrWhiteSpace(title))
                            {
                                var titles = SearchLanguages
                                    .Select(lang => AppHost.Localization.GetString(key, lang, string.Empty));
                                var cmdClass =
                                    key.Contains("Report", StringComparison.OrdinalIgnoreCase) ||
                                    tab.Contains("Report", StringComparison.OrdinalIgnoreCase)
                                        ? "Reports"
                                        : key.StartsWith("Tools.", StringComparison.Ordinal) ||
                                          key.Contains("Options", StringComparison.OrdinalIgnoreCase)
                                            ? "Settings"
                                            : key.Contains("Help", StringComparison.OrdinalIgnoreCase)
                                                ? "Help"
                                                : "Commands";
                                commands.Add(new PaletteCommand
                                {
                                    Key = key,
                                    Title = title,
                                    Class = cmdClass,
                                    SearchText = string.Join(" ", titles.Append(key).Append(tab).Append(group)),
                                    Button = button
                                });
                            }
                        }
                    }

                    foreach (var child in LogicalTreeHelper.GetChildren(current))
                    {
                        if (child is DependencyObject node)
                            Collect(node, tab, group);
                    }
                }

                Collect(RibbonControl, string.Empty, string.Empty);

                if (AppHost.Permissions.Has(PermCat.Help.View) && seen.Add("Help.Title"))
                {
                    commands.Add(new PaletteCommand
                    {
                        Key = "Help.Title",
                        Title = Loc.Get("Help.Title", "Help"),
                        Class = "Help",
                        SearchText = string.Join(" ",
                            SearchLanguages.Select(lang =>
                                AppHost.Localization.GetString("Help.Title", lang, string.Empty))),
                        Action = () =>
                        {
                            var help = new HelpWin { Owner = this };
                            ShouTech.App.Services.WindowActivator.ShowModeless(help, this);
                        }
                    });
                }

                if (seen.Add("QuickAccess.Customize"))
                {
                    commands.Add(new PaletteCommand
                    {
                        Key = "QuickAccess.Customize",
                        Title = Loc.Get("QuickAccess.Customize", "Customize Quick Access"),
                        Class = "Settings",
                        SearchText = string.Join(" ",
                            SearchLanguages.Select(lang =>
                                AppHost.Localization.GetString("QuickAccess.Customize", lang, string.Empty))),
                        Action = () => OnCustomizeQuickAccessClick(this, new RoutedEventArgs())
                    });
                }

                if (commands.Count == 0)
                    return;

                var favorites = LoadCommandKeys("CommandFavorites");
                var recent = LoadCommandKeys("CommandRecent");
                foreach (var command in commands)
                {
                    command.IsFavorite = favorites.Contains(command.Key, StringComparer.Ordinal);
                    var rank = recent.IndexOf(command.Key);
                    command.RecentRank = rank < 0 ? int.MaxValue : rank;
                }

                var dialog = new Window
                {
                    Owner = this,
                    Title = Loc.Get("CommandSearch.Title", "Tell me what you want to do"),
                    Width = 620,
                    Height = 540,
                    MinWidth = 440,
                    MinHeight = 340,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ShowInTaskbar = false,
                    FlowDirection = FlowDirection,
                    FontFamily = FontFamily,
                    FontSize = FontSize,
                    Background = TryFindResource("ShellUnifiedLightBrush") as Brush ?? Background,
                    Foreground = TryFindResource("TextBrush") as Brush ?? Foreground
                };

                VisuId.ApplyWindow(dialog);
                Win11Chrome.Apply(dialog);

                var layout = new Grid { Margin = new Thickness(14) };
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var search = new TextBox
                {
                    Height = 36,
                    Margin = new Thickness(0, 0, 0, 6),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    FontFamily = FontFamily,
                    FontSize = FontSize
                };
                AutomationProperties.SetName(search, Loc.Get("CommandSearch.Title", "Tell me what you want to do"));
                AutomationProperties.SetHelpText(search, Loc.Get("CommandSearch.Hint", "Search windows, reports, settings and help. Ctrl+K"));
                search.SetResourceReference(Control.BackgroundProperty, "SurfaceSecondaryBrush");
                search.SetResourceReference(Control.ForegroundProperty, "TextBrush");
                layout.Children.Add(search);

                var hint = new TextBlock
                {
                    Text = Loc.Get("CommandSearch.Hint", "Search windows, reports, settings and help. Ctrl+K"),
                    Margin = new Thickness(0, 0, 0, 8),
                    Opacity = 0.78,
                    TextWrapping = TextWrapping.Wrap
                };
                Grid.SetRow(hint, 1);
                layout.Children.Add(hint);

                var results = new ListBox
                {
                    DisplayMemberPath = nameof(PaletteCommand.Display),
                    FontFamily = FontFamily,
                    FontSize = FontSize,
                    BorderThickness = new Thickness(1)
                };
                results.SetResourceReference(Control.BackgroundProperty, "SurfaceSecondaryBrush");
                results.SetResourceReference(Control.ForegroundProperty, "TextBrush");
                Grid.SetRow(results, 2);
                layout.Children.Add(results);
                AutomationProperties.SetName(results, Loc.Get("CommandSearch.Title", "Tell me what you want to do"));

                var favoriteButton = new Button
                {
                    Content = Loc.Get("CommandSearch.AddFavorite", "Add to favorites"),
                    MinWidth = 150,
                    Margin = new Thickness(0, 10, 8, 0),
                    Padding = new Thickness(10, 4, 10, 4)
                };
                var closeButton = new Button
                {
                    Content = Loc.Get("Common.Close", "Close"),
                    MinWidth = 90,
                    Margin = new Thickness(0, 10, 0, 0),
                    Padding = new Thickness(10, 4, 10, 4)
                };
                AutomationProperties.SetName(favoriteButton, favoriteButton.Content.ToString());
                AutomationProperties.SetName(closeButton, closeButton.Content.ToString());
                var bottom = new StackPanel { Orientation = Orientation.Horizontal };
                FlowAlign.End(bottom);
                bottom.Children.Add(favoriteButton);
                bottom.Children.Add(closeButton);
                Grid.SetRow(bottom, 3);
                layout.Children.Add(bottom);
                dialog.Content = layout;

                string ClassLabel(PaletteCommand command) =>
                    Loc.Get("CommandSearch." + command.Class, command.Class);

                void RefreshFavoriteButton()
                {
                    favoriteButton.Content = results.SelectedItem is PaletteCommand selected && selected.IsFavorite
                        ? Loc.Get("CommandSearch.RemoveFavorite", "Remove from favorites")
                        : Loc.Get("CommandSearch.AddFavorite", "Add to favorites");
                    AutomationProperties.SetName(favoriteButton, favoriteButton.Content.ToString());
                }

                void RefreshResults()
                {
                    var query = search.Text.Trim();
                    var filtered = commands
                        .Where(x => query.Length == 0 ||
                            x.SearchText.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                        .ToList();
                    foreach (var command in filtered)
                    {
                        command.Section = query.Length == 0 && command.IsFavorite
                            ? Loc.Get("CommandSearch.Favorites", "Favorites")
                            : query.Length == 0 && command.RecentRank != int.MaxValue
                                ? Loc.Get("CommandSearch.Recent", "Recent")
                                : ClassLabel(command);
                    }
                    filtered = query.Length == 0
                        ? filtered
                            .OrderByDescending(x => x.IsFavorite)
                            .ThenBy(x => x.RecentRank)
                            .ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
                            .ToList()
                        : filtered
                            .OrderByDescending(x => x.Title.StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
                            .ThenByDescending(x => x.IsFavorite)
                            .ThenBy(x => x.RecentRank)
                            .ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
                            .ToList();
                    results.ItemsSource = filtered;
                    if (filtered.Count > 0)
                        results.SelectedIndex = 0;
                    hint.Text = filtered.Count == 0
                        ? Loc.Get("CommandSearch.NoResults", "No matching command")
                        : Loc.Get("CommandSearch.Hint", "Search windows, reports, settings and help. Ctrl+K");
                    RefreshFavoriteButton();
                }

                void ToggleFavorite()
                {
                    if (results.SelectedItem is not PaletteCommand selected)
                        return;
                    selected.IsFavorite = !selected.IsFavorite;
                    if (selected.IsFavorite)
                    {
                        if (!favorites.Contains(selected.Key, StringComparer.Ordinal))
                            favorites.Insert(0, selected.Key);
                    }
                    else
                    {
                        favorites.RemoveAll(x => string.Equals(x, selected.Key, StringComparison.Ordinal));
                    }
                    SaveCommandKeys("CommandFavorites", favorites);
                    var key = selected.Key;
                    RefreshResults();
                    var restored = results.Items.OfType<PaletteCommand>()
                        .FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.Ordinal));
                    if (restored != null)
                    {
                        results.SelectedItem = restored;
                        results.ScrollIntoView(restored);
                    }
                    RefreshFavoriteButton();
                }

                void OpenSelected()
                {
                    if (results.SelectedItem is not PaletteCommand selected)
                        return;
                    if (selected.Button != null && !selected.Button.IsEnabled)
                        return;
                    RecordRecentCommand(selected.Key);
                    dialog.Close();
                    if (selected.Action != null)
                        selected.Action();
                    else if (selected.Button != null)
                        OnRibbonButtonClick(selected.Button, new RoutedEventArgs());
                }

                bool HandleKeys(KeyEventArgs keyEvent)
                {
                    if (keyEvent.Key == Key.D &&
                        (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                    {
                        ToggleFavorite();
                        return true;
                    }
                    if (keyEvent.Key == Key.Down && results.Items.Count > 0)
                    {
                        results.SelectedIndex = Math.Min(results.SelectedIndex + 1, results.Items.Count - 1);
                        results.ScrollIntoView(results.SelectedItem);
                        return true;
                    }
                    if (keyEvent.Key == Key.Up && results.Items.Count > 0)
                    {
                        results.SelectedIndex = Math.Max(results.SelectedIndex - 1, 0);
                        results.ScrollIntoView(results.SelectedItem);
                        return true;
                    }
                    if (keyEvent.Key == Key.Enter)
                    {
                        OpenSelected();
                        return true;
                    }
                    if (keyEvent.Key == Key.Escape)
                    {
                        dialog.Close();
                        return true;
                    }
                    return false;
                }

                search.TextChanged += (_, _) => RefreshResults();
                search.PreviewKeyDown += (_, keyEvent) => keyEvent.Handled = HandleKeys(keyEvent);
                results.MouseDoubleClick += (_, _) => OpenSelected();
                results.PreviewKeyDown += (_, keyEvent) => keyEvent.Handled = HandleKeys(keyEvent);
                results.SelectionChanged += (_, _) => RefreshFavoriteButton();
                favoriteButton.Click += (_, _) => ToggleFavorite();
                closeButton.Click += (_, _) => dialog.Close();

                RefreshResults();
                dialog.Loaded += (_, _) => search.Focus();
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "MWin.CommandPalette");
            }
        }

        private void OnWindowStateChanged(object? sender, EventArgs e)
        {
            // Native Windows caption owns minimize/maximize/close and
            // the title; no custom chrome state to refresh. The
            // recycle bin keeps its preferred position across
            // minimize/restore; only its displayed clamp is renewed.
            if (WindowState == WindowState.Minimized)
                CloseRibbonDropDown();
            else
            {
                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(ApplyRecycleBinPosition));
            }
        }

        private void OnMainWindowSizeChanged(
            object sender,
            SizeChangedEventArgs e)
        {
            if (RibbonControl != null)
            {
                RibbonControl.MaxWidth = Math.Max(240, e.NewSize.Width);
                if (RibbonControl.IsDropDownOpen)
                    ConstrainRibbonPopup(GetVisualDescendants<Popup>(RibbonControl)
                        .FirstOrDefault(p => p.IsOpen));
            }
            if (DataContext is MainShVM viewModel)
            {
                viewModel.LayoutDockedWindows(
                    InternalWindowDock.ActualWidth);
            }
        }

        private void OnDockedWindowsChanged(
            object? sender,
            NotifyCollectionChangedEventArgs e)
        {
            if (DataContext is not MainShVM viewModel)
                return;

            InternalWindowDock.Visibility =
                viewModel.DockedWindows.Count > 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            Dispatcher.BeginInvoke(
                new Action(() =>
                    viewModel.LayoutDockedWindows(
                        InternalWindowDock.ActualWidth)));
        }

        private void OnLanguageChanged(
            object? sender,
            EventArgs e)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                return;

            // Coalesce language notifications and yield to input before
            // touching the ribbon's large visual tree. The application
            // schedules the shared UiLoczr pass separately.
            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() =>
                {
                    try
                    {
                        LangDirSv.ApplyToWindow(this, updateApplicationResources: false);
                    }
                    catch (Exception exL237)
                    {
                        AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL237, "MWin.xaml.OnLanguageChanged");
                    }

                    ApplyUiDirection();
                    if (!_recycleBinUserMoved)
                    {
                        _recycleBinPreferredLeft = null;
                        _recycleBinPreferredTop = null;
                    }
                    ApplyRecycleBinPosition();
                    RefreshLocalizedText();
                    RefreshBackupAlert();
                    BaseWin.ApplyAutomationNames(this);
                }));
        }

        private void ApplyUiDirection()
        {
            var language = AppHost.Localization.GetCurrentLanguage();
            var direction =
                LanguageDirectionService.GetFlowDirection(language);
            FlowDirection = direction;

            if (QuickAccessBar != null)
                QuickAccessBar.FlowDirection = direction;

            if (RibbonControl != null)
                RibbonControl.FlowDirection = direction;

            if (MainStatusBar != null)
                MainStatusBar.FlowDirection = direction;

        }

        /// <summary>Shell Options consumers: toolbar/status-bar
        /// visibility and the idle auto-lock follow the saved user
        /// preferences. Auto-lock re-opens the login dialog after the
        /// configured idle minutes (0 = never).</summary>
        private void ApplyShellBehaviorPreferences()
        {
            var pref = UsrPref.Load();
            PosSyncEngine.StartBackgroundLoop();
            ApplyQuickAccessLayout(pref);
            // The ribbon is the main navigation and stays visible;
            // ShowToolBar governs the quick-access toolbar strip.
            if (QuickAccessBar != null)
                QuickAccessBar.Visibility = pref.ShowToolBar ? Visibility.Visible : Visibility.Collapsed;
            if (QuickAccessRow != null)
                QuickAccessRow.Height = pref.ShowToolBar ? GridLength.Auto : new GridLength(0);
            if (MainStatusBar != null)
                MainStatusBar.Visibility = pref.ShowStatusBar ? Visibility.Visible : Visibility.Collapsed;
            // Options -> Display: Hijri date beside the Gregorian.
            if (HijriStatusItem != null)
            {
                HijriStatusItem.Visibility = pref.ShowHijriDate ? Visibility.Visible : Visibility.Collapsed;
                if (pref.ShowHijriDate)
                {
                    var hijri = new System.Globalization.UmAlQuraCalendar();
                    var today = AppClock.Today;
                    HijriDateText.Text =
                        $"{hijri.GetDayOfMonth(today)} {hijri.GetMonth(today)} {hijri.GetYear(today)} AH";
                }
            }
            // Demo badge (Man 2026-12-30): without activation the
            // program is demo, display only, 50 entries or invoices,
            // badge clearly visible. No 15-day/100 trial anymore.
            if (DemoStatusItem != null)
            {
                var entitlements = AppHost.Entitlements;
                var demo = entitlements?.Current.IsTrial == true
                    || ShouTech.Tools.DemoPolicy.IsDemoActive();
                DemoStatusItem.Visibility = demo ? Visibility.Visible : Visibility.Collapsed;
                if (demo)
                    DemoBadgeText.Text = Loc.Get("License.DemoBadge", "DEMO - 50 entries or invoices")
                        + " (" + (entitlements?.DemoDocumentsRemaining ?? 50)
                            .ToString(System.Globalization.CultureInfo.CurrentCulture) + ")";
            }
            RefreshBackupAlert();
            // Voucher monitor is dangerous and admin-only (Man
            // 2026-12-25): its ribbon group never appears for a
            // non-admin session.
            if (BondsMonitoringGroup != null)
                BondsMonitoringGroup.Visibility = UsrSession.IsAdministrator
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            if (pref.AutoLockMinutes <= 0)
                return;
            var lastInputMs = AppClock.MonotonicMs;
            PreviewMouseMove += (_, _) => lastInputMs = AppClock.MonotonicMs;
            PreviewKeyDown += (_, _) => lastInputMs = AppClock.MonotonicMs;
            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(30)
            };
            timer.Tick += async (_, _) =>
            {
                if (AppClock.MonotonicMs - lastInputMs < pref.AutoLockMinutes * 60_000L)
                    return;
                timer.Stop();
                try
                {
                    await ComWin.ShowCompanyLoginAsync(this);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.AutoLock");
                }
                lastInputMs = AppClock.MonotonicMs;
                timer.Start();
            };
            timer.Start();
            Closed += (_, _) => timer.Stop();
        }

        private void RecycleBinLayer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (WindowState == WindowState.Minimized)
                return;

            ApplyRecycleBinPosition();
        }

        private void RestoreRecycleBinPosition()
        {
            if (RecycleBinLayer is null || RecycleBinCornerButton is null)
                return;

            var scope = RecycleBinPreferenceScope();
            var leftText = WinPref.LoadValue(scope, RecycleBinLeftPrefKey);
            var topText = WinPref.LoadValue(scope, RecycleBinTopPrefKey);
            if (double.TryParse(leftText, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var left) &&
                double.TryParse(topText, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var top) &&
                double.IsFinite(left) && double.IsFinite(top))
            {
                _recycleBinPreferredLeft = left;
                _recycleBinPreferredTop = top;
                _recycleBinUserMoved = true;
            }

            ApplyRecycleBinPosition();
        }

        private (double Width, double Height) RecycleBinButtonSize()
        {
            var width = RecycleBinCornerButton.ActualWidth > 0
                ? RecycleBinCornerButton.ActualWidth
                : RecycleBinCornerButton.Width;
            var height = RecycleBinCornerButton.ActualHeight > 0
                ? RecycleBinCornerButton.ActualHeight
                : RecycleBinCornerButton.Height;
            return (width, height);
        }

        private void EnsureRecycleBinPreferredPosition()
        {
            if (_recycleBinPreferredLeft is not null &&
                _recycleBinPreferredTop is not null)
                return;

            var width = RecycleBinLayer.ActualWidth;
            var height = RecycleBinLayer.ActualHeight;
            if (width <= 0 || height <= 0)
                return;

            var (buttonWidth, buttonHeight) = RecycleBinButtonSize();
            // Default: fully visible just above the status bar with
            // a small gap (the layer ends where the status bar
            // begins), opposite the language direction like the
            // clock: physical left in Arabic, right in LTR.
            _recycleBinPreferredLeft = IsArabicUi()
                ? 24
                : Math.Max(0, width - buttonWidth - 24);
            _recycleBinPreferredTop = Math.Max(0, height - buttonHeight - 8);
        }

        private void ApplyRecycleBinPosition()
        {
            if (RecycleBinLayer is null || RecycleBinCornerButton is null ||
                WindowState == WindowState.Minimized)
                return;

            // Defend the declared bounds against any central
            // compact-button pass: the whole bin image must show.
            RecycleBinCornerButton.Width = 96;
            RecycleBinCornerButton.Height = 76;
            RecycleBinCornerButton.MinWidth = 96;
            RecycleBinCornerButton.MinHeight = 76;
            RecycleBinCornerButton.Padding = new Thickness(0);
            Panel.SetZIndex(RecycleBinCornerButton, 51);
            EnsureRecycleBinPreferredPosition();
            if (_recycleBinPreferredLeft is null ||
                _recycleBinPreferredTop is null)
                return;

            var width = RecycleBinLayer.ActualWidth;
            var height = RecycleBinLayer.ActualHeight;
            if (width <= 0 || height <= 0)
                return;

            var (buttonWidth, buttonHeight) = RecycleBinButtonSize();
            var oldLeft = _recycleBinPreferredLeft.Value;
            var oldTop = _recycleBinPreferredTop.Value;
            // Clamp only what is displayed inside the main window;
            // the preferred position survives a smaller window.
            var left = Math.Clamp(oldLeft, 0, Math.Max(0, width - buttonWidth));
            var top = Math.Clamp(oldTop, 0, Math.Max(0, height - buttonHeight));
            Canvas.SetLeft(RecycleBinCornerButton, left);
            Canvas.SetTop(RecycleBinCornerButton, top);
            RecycleBinCornerButton.FlowDirection = FlowDirection.LeftToRight;
            RecycleBinCornerButton.Visibility = Visibility.Visible;
        }

        private void RecycleBin_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (RecycleBinLayer is null || RecycleBinCornerButton is null)
                return;

            _recycleBinDragOrigin = e.GetPosition(RecycleBinLayer);
            _recycleBinPositionOrigin = new Point(
                Canvas.GetLeft(RecycleBinCornerButton),
                Canvas.GetTop(RecycleBinCornerButton));
            _recycleBinDragging = false;
            _suppressRecycleBinClick = false;
        }

        private void RecycleBin_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed ||
                RecycleBinLayer is null ||
                RecycleBinCornerButton is null)
                return;

            var current = e.GetPosition(RecycleBinLayer);
            var deltaX = current.X - _recycleBinDragOrigin.X;
            var deltaY = current.Y - _recycleBinDragOrigin.Y;
            if (!_recycleBinDragging)
            {
                if (Math.Abs(deltaX) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(deltaY) < SystemParameters.MinimumVerticalDragDistance)
                    return;

                _recycleBinDragging = true;
                RecycleBinCornerButton.CaptureMouse();
            }

            // Dragging is the only action that changes the preferred
            // position, and it stays inside the main window.
            var (buttonWidth, buttonHeight) = RecycleBinButtonSize();
            _recycleBinPreferredLeft = Math.Clamp(
                _recycleBinPositionOrigin.X + deltaX,
                0, Math.Max(0, RecycleBinLayer.ActualWidth - buttonWidth));
            _recycleBinPreferredTop = Math.Clamp(
                _recycleBinPositionOrigin.Y + deltaY,
                0, Math.Max(0, RecycleBinLayer.ActualHeight - buttonHeight));
            ApplyRecycleBinPosition();
            e.Handled = true;
        }

        private void RecycleBin_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_recycleBinDragging || RecycleBinCornerButton is null)
                return;

            _recycleBinDragging = false;
            RecycleBinCornerButton.ReleaseMouseCapture();
            ApplyRecycleBinPosition();
            SaveRecycleBinPosition();
            _suppressRecycleBinClick = true;
            e.Handled = true;
        }

        private static string RecycleBinPreferenceScope()
        {
            var company = AppState.CurrentCompanyCode ?? "no-company";
            var user = AppState.CurrentUser?.Username ?? "anonymous";
            return $"{company}/{user}/MWin";
        }

        private void SaveRecycleBinPosition()
        {
            if (_recycleBinPreferredLeft is null ||
                _recycleBinPreferredTop is null)
                return;

            var culture = System.Globalization.CultureInfo.InvariantCulture;
            WinPref.SaveValue(
                RecycleBinPreferenceScope(),
                RecycleBinLeftPrefKey,
                _recycleBinPreferredLeft.Value.ToString("R", culture));
            WinPref.SaveValue(
                RecycleBinPreferenceScope(),
                RecycleBinTopPrefKey,
                _recycleBinPreferredTop.Value.ToString("R", culture));
        }

        private static bool IsArabicUi()
        {
            var language = AppHost.Localization.GetCurrentLanguage()
                ?? App.CurrentLanguageCode
                ?? string.Empty;
            if (LanguageDirectionService.IsRtl(language))
                return true;
            if (language.StartsWith("ar", StringComparison.OrdinalIgnoreCase))
                return true;
            var appLang = App.CurrentLanguageCode ?? string.Empty;
            return appLang.StartsWith("ar", StringComparison.OrdinalIgnoreCase);
        }

        private sealed class QuickAccessEntry
        {
            public required string ActionKey { get; init; }
            public required string LabelKey { get; init; }
            public required Button Button { get; init; }
        }

        private void CaptureQuickAccessEntries()
        {
            if (_quickAccessEntries != null || QuickAccessPanel == null)
                return;

            _quickAccessEntries = new List<QuickAccessEntry>();
            _quickAccessPinned = new List<Button>();
            foreach (var button in QuickAccessPanel.Children.OfType<Button>())
            {
                if (ReferenceEquals(button, QuickRecycleBinButton))
                {
                    _quickAccessPinned.Add(button);
                    continue;
                }

                var labelKey = LocProps.GetKey(button);
                var actionKey = button.Tag as string;
                if (string.IsNullOrWhiteSpace(actionKey))
                    actionKey = labelKey;
                if (string.IsNullOrWhiteSpace(actionKey) || string.IsNullOrWhiteSpace(labelKey))
                    continue;

                _quickAccessEntries.Add(new QuickAccessEntry
                {
                    ActionKey = actionKey,
                    LabelKey = labelKey,
                    Button = button
                });
            }
        }

        private void ApplyQuickAccessLayout(UsrPref pref)
        {
            if (QuickAccessPanel == null)
                return;

            CaptureQuickAccessEntries();
            if (_quickAccessEntries == null)
                return;

            var available = _quickAccessEntries.ToDictionary(x => x.ActionKey, StringComparer.Ordinal);
            var ordered = new List<QuickAccessEntry>();
            if (pref.QuickAccessCustomized)
            {
                foreach (var key in pref.QuickAccessOrder)
                    if (available.TryGetValue(key, out var entry) && !ordered.Contains(entry))
                        ordered.Add(entry);
            }
            else
            {
                ordered.AddRange(_quickAccessEntries);
            }

            QuickAccessPanel.Children.Clear();
            foreach (var entry in ordered)
                QuickAccessPanel.Children.Add(entry.Button);
            if (_quickAccessPinned != null)
                foreach (var button in _quickAccessPinned)
                    QuickAccessPanel.Children.Add(button);
        }

        private void OnCustomizeQuickAccessClick(object sender, RoutedEventArgs e)
        {
            try
            {
                CaptureQuickAccessEntries();
                if (_quickAccessEntries == null || _quickAccessEntries.Count == 0)
                    return;

                var pref = UsrPref.Load();
                var ordered = pref.QuickAccessCustomized
                    ? pref.QuickAccessOrder.Select(key => _quickAccessEntries.FirstOrDefault(x => x.ActionKey == key))
                        .Where(x => x != null).Cast<QuickAccessEntry>().ToList()
                    : _quickAccessEntries.ToList();
                foreach (var entry in _quickAccessEntries)
                    if (!ordered.Contains(entry)) ordered.Add(entry);

                var dialog = new Window
                {
                    Owner = this,
                    Title = Loc.Get("QuickAccess.Customize", "Customize Quick Access"),
                    Width = 470,
                    Height = 560,
                    MinWidth = 380,
                    MinHeight = 360,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ShowInTaskbar = false,
                    FlowDirection = FlowDirection,
                    FontFamily = FontFamily,
                    FontSize = FontSize,
                    Background = TryFindResource("ShellUnifiedLightBrush") as Brush ?? Background,
                    Foreground = TryFindResource("TextBrush") as Brush ?? Foreground
                };
                VisuId.ApplyWindow(dialog);
                Win11Chrome.Apply(dialog);

                var root = new Grid { Margin = new Thickness(14) };
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var hint = new TextBlock
                {
                    Text = Loc.Get("QuickAccess.Hint", "Select commands and use the arrows to change their order."),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 10)
                };
                root.Children.Add(hint);

                var list = new ListBox { BorderThickness = new Thickness(1), Padding = new Thickness(4) };
                list.SetResourceReference(Control.BackgroundProperty, "SurfaceSecondaryBrush");
                list.SetResourceReference(Control.ForegroundProperty, "TextBrush");
                Grid.SetRow(list, 1);
                root.Children.Add(list);

                var selectedKeys = new HashSet<string>(
                    pref.QuickAccessCustomized
                        ? pref.QuickAccessOrder
                        : _quickAccessEntries.Select(x => x.ActionKey),
                    StringComparer.Ordinal);

                void RebuildList(QuickAccessEntry? selected = null)
                {
                    list.Items.Clear();
                    foreach (var entry in ordered)
                    {
                        var check = new CheckBox
                        {
                            Content = Loc.Get(entry.LabelKey, entry.LabelKey),
                            Tag = entry,
                            IsChecked = selectedKeys.Contains(entry.ActionKey),
                            Margin = new Thickness(4, 5, 4, 5),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        check.Checked += (_, _) => selectedKeys.Add(entry.ActionKey);
                        check.Unchecked += (_, _) => selectedKeys.Remove(entry.ActionKey);
                        list.Items.Add(check);
                        if (ReferenceEquals(entry, selected)) list.SelectedItem = check;
                    }
                    if (list.SelectedIndex < 0 && list.Items.Count > 0) list.SelectedIndex = 0;
                }

                var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
                var moveUp = new Button { Content = Loc.Get("QuickAccess.Up", "Move up"), MinWidth = 76, Margin = new Thickness(0, 0, 6, 0) };
                var moveDown = new Button { Content = Loc.Get("QuickAccess.Down", "Move down"), MinWidth = 76, Margin = new Thickness(0, 0, 6, 0) };
                var save = new Button { Content = Loc.Get("Common.Save", "Save"), MinWidth = 82, Margin = new Thickness(6, 0, 0, 0), IsDefault = true };
                var cancel = new Button { Content = Loc.Get("Common.Cancel", "Cancel"), MinWidth = 82, Margin = new Thickness(6, 0, 0, 0), IsCancel = true };
                foreach (var button in new[] { moveUp, moveDown, save, cancel })
                    button.SetResourceReference(FrameworkElement.StyleProperty, "VisuButtonStyle");
                DockPanel.SetDock(cancel, Dock.Right);
                DockPanel.SetDock(save, Dock.Right);
                footer.Children.Add(cancel);
                footer.Children.Add(save);
                footer.Children.Add(moveDown);
                footer.Children.Add(moveUp);
                Grid.SetRow(footer, 2);
                root.Children.Add(footer);

                moveUp.Click += (_, _) =>
                {
                    var index = list.SelectedIndex;
                    if (index <= 0) return;
                    var selected = ordered[index];
                    (ordered[index - 1], ordered[index]) = (ordered[index], ordered[index - 1]);
                    RebuildList(selected);
                };
                moveDown.Click += (_, _) =>
                {
                    var index = list.SelectedIndex;
                    if (index < 0 || index >= ordered.Count - 1) return;
                    var selected = ordered[index];
                    (ordered[index + 1], ordered[index]) = (ordered[index], ordered[index + 1]);
                    RebuildList(selected);
                };
                save.Click += (_, _) =>
                {
                    pref.QuickAccessCustomized = true;
                    pref.QuickAccessOrder = ordered
                        .Where(x => selectedKeys.Contains(x.ActionKey))
                        .Select(x => x.ActionKey)
                        .ToList();
                    pref.Save();
                    ApplyQuickAccessLayout(pref);
                    dialog.DialogResult = true;
                    dialog.Close();
                };
                cancel.Click += (_, _) => dialog.Close();
                RebuildList();
                dialog.Content = root;
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "MWin.CustomizeQuickAccess");
            }
        }

        // Quick Access Bar: each navigation button carries the same action key
        // the ribbon uses in its Tag, and is routed through the exact chain the
        // ribbon click uses (RibbonReportRouter -> RibbonNav -> RptNav ->
        // MainShVM.HandleRibbonAction), so a quick-bar button always opens the
        // same window as its ribbon counterpart.
        private void OnQuickAccessClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button)
                return;

            var actionKey = button.Tag as string;

            if (string.IsNullOrWhiteSpace(actionKey))
                return;

            try
            {
                var noticeModule = NavGate.ModuleRequiringNotice(actionKey);
                if (noticeModule is not null)
                {
                    var info = AppHost.Errors.Resolve(ErrorCodes.ModuleNotLicensed);
                    DlgSvc.Info(this, info.Message, Title);
                }

                // Quick routes whose ribbon counterparts are
                // special-cased in OnRibbonButtonClick open the same
                // real window here, not a router fallback.
                if (string.Equals(actionKey, "Inventory.ItemCard", StringComparison.Ordinal))
                {
                    OpenItemCard();
                    return;
                }

                if (string.Equals(actionKey, "Menu.Backup", StringComparison.Ordinal))
                {
                    OpenBackupWindow();
                    return;
                }

                if (string.Equals(actionKey, "View.InfoWindow", StringComparison.Ordinal))
                {
                    InfoWin.ShowLast(this);
                    return;
                }

                if (RibbonReportRouter.TryHandle(actionKey, this))
                    return;

                if (RibbonNav.TryHandle(actionKey, this))
                    return;

                if (RptNav.TryHandle(actionKey, this))
                    return;

                if (DataContext is MainShVM viewModel)
                {
                    viewModel.HandleRibbonAction(
                        button.ToolTip?.ToString(),
                        actionKey,
                        null,
                        null);
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.NavigationFailed,
                    ex,
                    "MWin.xaml.OnQuickAccessClick");
            }
        }

        // Quick Access Bar Reports button: opens the ribbon on the Reports tab,
        // exactly like clicking the Reports menu.
        private void OnQuickReportsClick(object sender, RoutedEventArgs e)
        {
            try
            {
                ShowRibbonTab("TabReports");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.ShellOperationFailed,
                    ex,
                    "MWin.xaml.OnQuickReportsClick");
            }
        }

        private bool _recycleBinOpen;

        private void OnRecycleBinClick(object sender, RoutedEventArgs e)
        {
            if (_suppressRecycleBinClick)
            {
                _suppressRecycleBinClick = false;
                return;
            }

            if (_recycleBinOpen)
                return;

            _recycleBinOpen = true;
            try
            {
                var bin = new BinWin { Owner = this };
                // Modeless (Man 2026-12-30): badge + open flag settle
                // when the bin closes, not by blocking the shell.
                ShouTech.App.Services.WindowActivator.ShowModeless(bin, this, () =>
                {
                    _recycleBinOpen = false;
                    _ = RefreshRecycleBinBadgeAsync();
                });
            }
            catch (Exception ex)
            {
                _recycleBinOpen = false;
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.xaml.OnRecycleBinClick");
                DlgSvc.Error(this, ex.Message, "Recycle Bin");
            }
        }

        // Shell alert from the real backup store: the same
        // 7-day staleness rule Options and the self-check use.
        // No backup yet and a stale newest backup both alert;
        // a fresh backup hides the item.
        private void RefreshBackupAlert()
        {
            if (BackupAlertStatusItem == null || BackupAlertText == null)
                return;

            try
            {
                var company = AppState.CurrentCompanyCode ?? string.Empty;
                if (string.IsNullOrWhiteSpace(company))
                {
                    BackupAlertStatusItem.Visibility = Visibility.Collapsed;
                    return;
                }

                var files = AppHost.Backup.ListBackups(company);
                if (files.Count == 0)
                {
                    BackupAlertText.Text = Loc.Get("Options.BackupNever", "No backup has been taken for this company yet.");
                    BackupAlertStatusItem.Visibility = Visibility.Visible;
                    return;
                }

                var newest = files[0].LastWriteUtc;
                foreach (var file in files)
                    if (file.LastWriteUtc > newest)
                        newest = file.LastWriteUtc;

                var days = (int)Math.Floor((AppClock.UtcNow - newest).TotalDays);
                BackupAlertText.Text = Loc.Get("Options.BackupStale", "Warning: the last backup is more than 7 days old.");
                BackupAlertStatusItem.Visibility = days > 7 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.xaml.RefreshBackupAlert");
                BackupAlertStatusItem.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>Owner photo 2026-12-31: the ribbon drop-down
        /// floated above another program. A WPF Popup is its own
        /// top-level window; opened programmatically it has no
        /// mouse capture to auto-close on outside click or app
        /// switch, and no Topmost is set anywhere. Close it
        /// explicitly on command click, Esc, minimize and window
        /// deactivation (switching programs), so ShouTech keeps
        /// normal Windows z-order behind the clicked program.</summary>
        private void CloseRibbonDropDown()
        {
            if (RibbonControl?.IsDropDownOpen == true)
                RibbonControl.IsDropDownOpen = false;
        }

        private void OnRibbonDropDownChanged(object? sender, EventArgs e)
        {
            if (RibbonControl == null)
                return;
            // Hiding the menu moves nothing: the clock stays fixed
            // below the expanded ribbon (owner video 2026-12-31).
            if (!RibbonControl.IsDropDownOpen)
                return;

            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() =>
                {
                    if (RibbonControl == null || !RibbonControl.IsDropDownOpen)
                        return;
                    var popup = GetVisualDescendants<Popup>(RibbonControl)
                        .FirstOrDefault(p => p.IsOpen);
                    ConstrainRibbonPopup(popup);
                    var height = (popup?.Child as FrameworkElement)?.ActualHeight ?? 0;
                    if (height <= 0)
                        height = RibbonControl.Items.OfType<RibbonTab>()
                            .FirstOrDefault(tab => tab.IsSelected)?.ActualHeight ?? 0;
                    if (height <= 0)
                        height = 100;
                    // The clock already sits fixed below the
                    // expanded ribbon; only raise its clearance if
                    // this menu is taller than the reserved space.
                    // Daily information does not move.
                    EnsureClockBelowRibbon(Math.Max(0, height - 12));
                }));
        }

        /// <summary>Owner defect 2026-12-23: shrinking the main
        /// window let the ribbon menu strip extend beyond the
        /// window bounds. The opened ribbon popup is capped to
        /// the window width (groups wrap/scroll inside it) and
        /// shifted back inside at any resize/DPI/language.</summary>
        private void ConstrainRibbonPopup(Popup? popup)
        {
            if (popup?.Child is not FrameworkElement child)
                return;
            var maxWidth = Math.Max(240, ActualWidth - 8);
            child.MaxWidth = maxWidth;
            if (child.ActualWidth > maxWidth)
                child.Width = maxWidth;
            // In RTL the popup grows leftwards past the window;
            // pull it back so its edge stays inside.
            var overflow = child.ActualWidth - ActualWidth;
            popup.HorizontalOffset = overflow > 0
                ? (FlowDirection == FlowDirection.RightToLeft ? overflow : -overflow)
                : 0;
        }

        private void EnsureClockBelowRibbon(double clearance)
        {
            var dashboard = (DataContext as MainShVM)?.CurrentContent as DashVw;
            dashboard?.EnsureClockBelowRibbon(clearance);
        }

        private async Task RefreshRecycleBinBadgeAsync()
        {
            // Constructor, activation and delete/restore/company
            // switch can all ask at once: run one refresh, queue
            // at most one rerun, never a pile of badge queries.
            if (_recycleBinRefreshRunning)
            {
                _recycleBinRefreshQueued = true;
                return;
            }

            // Activation fires on every focus change; the badge count
            // is a metadata scan + UNION count over the bin catalog.
            // At most one automatic refresh per 30 s (delete/restore
            // paths queue through the running flag above and the
            // count is never stale by more than that window).
            if (AppClock.UtcNow - _recycleBinBadgeAt < TimeSpan.FromSeconds(30))
                return;
            _recycleBinBadgeAt = AppClock.UtcNow;

            _recycleBinRefreshRunning = true;
            try
            {
                do
                {
                    _recycleBinRefreshQueued = false;
                    await RefreshRecycleBinBadgeOnceAsync().ConfigureAwait(true);
                }
                while (_recycleBinRefreshQueued);
            }
            finally
            {
                _recycleBinRefreshRunning = false;
            }
        }

        private async Task RefreshRecycleBinBadgeOnceAsync()
        {
            try
            {
                var company = AppState.CurrentCompanyCode ?? string.Empty;
                var count = await RecycleBinSvc.CountAsync(company).ConfigureAwait(true);

                var title = Loc.Get("RecycleBin.Title", "Recycle Bin");
                var tooltip = (count > 0
                    ? Loc.Get("RecycleBin.FullTooltip", "{title} — {count} deleted item(s)")
                    : Loc.Get("RecycleBin.EmptyTooltip", "{title} — empty"))
                    .Replace("{title}", title, StringComparison.Ordinal)
                    .Replace("{count}", count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
                var image = new BitmapImage(new Uri(
                    count > 0
                        ? "pack://application:,,,/Resources/Ico/ArchiveBinFull.png"
                        : "pack://application:,,,/Resources/Ico/ArchiveBinEmpty.png",
                    UriKind.Absolute));
                if (RecycleBinCornerImage != null)
                    RecycleBinCornerImage.Source = image;
                foreach (var button in new[] { RecycleBinCornerButton, QuickRecycleBinButton })
                    if (button != null)
                        AutomationProperties.SetName(button, tooltip);


                if (RecycleBinCornerButton != null)
                    RecycleBinCornerButton.ToolTip = tooltip;

                if (QuickRecycleBinButton != null)
                    QuickRecycleBinButton.ToolTip = tooltip;

            }
            catch (Exception exL395)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL395, "MWin.xaml.RefreshRecycleBinBadgeAsync");
                // Badge refresh must never interrupt the shell.
            }
        }

        // Options -> Behavior: ConfirmOnExit governs leaving the
        // program (close button, Alt+X, system close alike).
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (UsrPref.Load().ConfirmOnExit
                && !DlgSvc.Confirm(this, (WpfApp.Current as App)?.Localization?.GetString("Options.ConfirmExitPrompt")
                        ?? "Options.ConfirmExitPrompt", Title))
            {
                e.Cancel = true;
                return;
            }
            WinPref.SaveGeometry(this, "MWin");
            base.OnClosing(e);
        }

        private void RefreshLocalizedText()
        {
            if (RibbonImportDataButton != null)
            {
                RibbonImportDataButton.Label =
                    AppServiceHost.Localization.GetString(
                        "Menu.Import",
                        "Import Data");
            }

            if (RibbonExportDataButton != null)
            {
                RibbonExportDataButton.Label =
                    AppServiceHost.Localization.GetString(
                        "Menu.Export",
                        "Export Data");
            }
        }

        /// <summary>Ribbon routing by stable localization key,
        /// not object identity alone: an overflow/quick-access
        /// copy of a ribbon button is a different object with
        /// the same key, and reference-only routing silently
        /// dropped its click into the generic module handler
        /// (window never opens). Every named ribbon button
        /// routes through here.</summary>
        private static bool IsRibbonButton(
            RibbonButton button, RibbonButton named, string key) =>
            ReferenceEquals(button, named)
            || string.Equals(LocProps.GetKey(button), key,
                StringComparison.Ordinal);

        private void LaunchRootTool(string toolId)
        {
            var tool = ShouTech.Tools.ToolCat.Find(toolId);
            if (tool is null)
                return;
            var exe = System.IO.Path.Combine(AppContext.BaseDirectory, tool.ExeName);
            if (!System.IO.File.Exists(exe))
            {
                DlgSvc.Warning(this, tool.ExeName, Title);
                return;
            }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true,
            });
        }

        private void OnRibbonButtonClick(
            object sender,
            RoutedEventArgs e)
        {
            // Router guard: a window constructor / router failure must
            // surface as the cataloged navigation error, never as an
            // unhandled crash that takes the shell down with it.
            // Man 2026-12-31: the ribbon dropdown stayed above
            // the opened window (DatWin photo). Close it before
            // ANY command path runs — direct-Show paths in this
            // handler bypass WindowActivator's own close.
            ShouTech.App.Services.WindowActivator.CloseShellRibbonPopups();
            try
            {
                OnRibbonButtonClickCore(sender, e);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.NavigationFailed,
                    ex,
                    "MWin.xaml.OnRibbonButtonClick");
                var info = AppHost.Errors.Resolve(ErrorCodes.NavigationFailed);
                // Numbered localized message WITH the real cause,
                // never the generic sentence alone (CO-3015 rule).
                DlgSvc.Error(this,
                    $"[{info.Code}] {info.Message}\n{ex.Message}", Title);
            }
        }

        private void OnRibbonButtonClickCore(
            object sender,
            RoutedEventArgs e)
        {
            if (sender is not RibbonButton button)
                return;

            RecordRecentCommand(LocProps.GetKey(button));

            // Root tools (stages 14-16): standalone exes beside the
            // main program, also reachable from the icon right-click
            // menu. Main-only tools stay in this window by design.
            var rootTool = LocProps.GetKey(button) switch
            {
                "Tools.ContactCompany" => "supp",
                "Tools.RepairDatabases" => "fix",
                "Tools.ServerInfo" => "srv",
                "Tools.UpdateRepair" => "upd",
                "Tools.Activate" => "act",
                _ => null,
            };
            if (rootTool is not null)
            {
                LaunchRootTool(rootTool);
                return;
            }

            // Demo guard: most windows are disabled in demo mode by
            // the explicit DemoPolicy list; activating later deletes
            // nothing.
            if (ShouTech.Tools.DemoPolicy.IsDemoActive() &&
                !ShouTech.Tools.DemoPolicy.WindowAllowed(LocProps.GetKey(button) ?? ""))
            {
                DlgSvc.Info(this, Loc.Get("License.DemoBadge", "DEMO - 50 entries or invoices"), Title);
                return;
            }

            // License navigation guard (LIC-8002): a module outside
            // the license is announced once per session with its
            // cataloged message; the window still opens view-only.
            var noticeModule = NavGate.ModuleRequiringNotice(LocProps.GetKey(button));
            if (noticeModule is not null)
            {
                var info = AppHost.Errors.Resolve(ErrorCodes.ModuleNotLicensed);
                DlgSvc.Info(this, info.Message, Title);
            }

            // View > Information > Info window
            // opens the shared information window from the main menu surface.
            if (string.Equals(
                    LocProps.GetKey(button),
                    "View.InfoWindow",
                    StringComparison.Ordinal))
            {
                try
                {
                    InfoWin.ShowLast(this);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(
                        ErrorCodes.ShellOperationFailed,
                        ex,
                        "MWin.xaml.View.InfoWindow");
                }

                return;
            }

            // Tools > Options opens the general Options window
            // (services phase B1); the POS device settings keep their
            // own window, reachable from OptWin's POS section.
            if (string.Equals(LocProps.GetKey(button), "Tools.Options", StringComparison.Ordinal))
            {
                ShouTech.App.Services.WindowActivator.ShowModeless(new OptWin(), this);
                return;
            }

            // =====================================================
            // Backup
            // =====================================================

            if (string.Equals(
                    LocProps.GetKey(button),
                    "Menu.Backup",
                    StringComparison.Ordinal))
            {
                OpenBackupWindow();
                return;
            }

            // =====================================================
            // Restore Backup
            // =====================================================

            if (IsRibbonButton(button, RibbonRestoreBackupButton, "Menu.RestoreBackup"))
            {
                OpenBackupWindow();
                return;
            }

            // =====================================================
            // Class Card (Inventory)
            // =====================================================

            if (IsRibbonButton(button, RibbonClassCardButton, "Inventory.ClassCard"))
            {
                OpenClassCard();
                return;
            }

			// =====================================================
            // Warehouse card(Inventory)
            // =====================================================
			
			if (IsRibbonButton(button, RibbonWarehouseCardButton, "Inventory.WarehouseCard"))
			{
				OpenWarehouseCard();
				return;
			}
			

            // =====================================================
            // Chart of Accounts
            // =====================================================

            if (IsRibbonButton(button, RibbonChartOfAccountsButton, "Accounts.ChartOfAccounts"))
            {
                OpenChartOfAccounts();
                return;
            }

            // =====================================================
            // Account Card
            // =====================================================

            if (IsRibbonButton(button, RibbonAccountCardButton, "AccountCard"))
            {
                OpenAccountCard();
                return;
            }

            // =====================================================
            // Item Card (Inventory)
            // =====================================================

            if (IsRibbonButton(button, RibbonItemCardButton, "Inventory.ItemCard"))
            {
                OpenItemCard();
                return;
            }

            // =====================================================
            // Items groups (Inventory)
            // =====================================================

            if (IsRibbonButton(button, RibbonItemGroupsButton, "Inventory.ItemGroups"))
            {
                OpenItemGroups();
                return;
            }

            if (IsRibbonButton(button, RibbonItemTreeButton, "Inventory.ItemTree"))
            {
                OpenItemDirectory();
                return;
            }

            if (string.Equals(
                    LocProps.GetKey(button),
                    "Inventory.InventoryAdjustment",
                    StringComparison.Ordinal))
            {
                WhsWin.OpenStockCount(this, isAdjustment: true);
                return;
            }

            if (string.Equals(
                    LocProps.GetKey(button),
                    "Inventory.TransferItem",
                    StringComparison.Ordinal))
            {
                MatMergeWin.Open(this);
                return;
            }

            // =====================================================
            // Import
            // =====================================================

            if (IsRibbonButton(button, RibbonImportDataButton, "Menu.Import"))
            {
                OpenDataWindow(
                    exportMode: false);

                return;
            }

            // =====================================================
            // Export
            // =====================================================

            if (IsRibbonButton(button, RibbonExportDataButton, "Menu.Export"))
            {
                OpenDataWindow(
                    exportMode: true);

                return;
            }

            // =====================================================
            // Reports / Invoices / commercial documents (Batch 2+)
            // =====================================================

            {
                var reportKey = LocProps.GetKey(button);
                if (RibbonReportRouter.TryHandle(reportKey, this))
                    return;
                if (RibbonNav.TryHandle(reportKey, this))
                    return;
                if (RptNav.TryHandle(reportKey, this))
                    return;
            }

            // =====================================================
            // Generic Ribbon action
            // =====================================================

            var tab =
                FindParentRibbonTab(button);

            if (DataContext is MainShVM viewModel)
            {
                // Always dispatch Ribbon actions by their stable
                // localization key. The visible label changes
                // with the selected language.
                var actionKey =
                    LocProps.GetKey(button);

                viewModel.HandleRibbonAction(
                    button.Label,
                    actionKey,
                    tab?.Name,
                    tab?.Header?.ToString());
            }
        }

        private void OpenBackupWindow()
        {
            if (_bkpWindow is not null)
            {
                if (_bkpWindow.WindowState ==
                    WindowState.Minimized)
                {
                    _bkpWindow.WindowState =
                        WindowState.Normal;
                }

                _bkpWindow.Activate();
                _bkpWindow.Focus();

                return;
            }

            _bkpWindow = new BkpWin();
            // Exclusive (Man 2026-12-30): closes other work windows
            // and blocks new ones until backup closes; centred.
            if (!ShouTech.App.Services.WindowActivator.ShowModeless(_bkpWindow, this, () =>
                {
                    _bkpWindow = null;
                    RefreshBackupAlert();
                    ActivateMainWindow();
                }))
                _bkpWindow = null;
        }

        private void ApplyWindowPreferences()
        {
            try
            {
                var pref = UsrPref.Load();

                pref.ApplyToWindow(this);
            }
            catch (Exception exL914)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL914, "MWin.xaml.ApplyWindowPreferences");
                // Non-fatal.
            }
        }

        protected override void OnClosed(
            EventArgs e)
        {
            _isClosing = true;

            try
            {
                var pref = UsrPref.Load();

                pref.SaveFromWindow(this);
                pref.Save();
            }
            catch (Exception exL932)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL932, "MWin.xaml.OnClosed");
                // Non-fatal.
            }

            base.OnClosed(e);
        }

        private void ActivateMainWindow()
        {
            if (_isClosing || !IsVisible)
                return;

            Dispatcher.BeginInvoke(
                DispatcherPriority.ApplicationIdle,
                new Action(() =>
                {
                    if (_isClosing || !IsVisible)
                        return;

                    if (WindowState ==
                        WindowState.Minimized)
                    {
                        WindowState =
                            WindowState.Normal;
                    }

                    Activate();
                    Focus();

                    try
                    {
                        var handle =
                            new WindowInteropHelper(this).Handle;

                        if (handle != IntPtr.Zero)
                        {
                            SetForegroundWindow(handle);
                        }
                    }
                    catch (Exception exL972)
                    {
                        AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL972, "MWin.xaml.ActivateMainWindow");
                        // Foreground activation is best-effort.
                    }
                }));
        }

        private void OnSourceInitialized(
            object? sender,
            EventArgs e)
        {
            var source =
                PresentationSource.FromVisual(this)
                as HwndSource;

            source?.AddHook(WindowProc);
        }

        private IntPtr WindowProc(
            IntPtr hwnd,
            int msg,
            IntPtr wParam,
            IntPtr lParam,
            ref bool handled)
        {
            const int WM_GETMINMAXINFO = 0x0024;
            const int MONITOR_DEFAULTTONEAREST = 0x00000002;

            if (msg != WM_GETMINMAXINFO)
                return IntPtr.Zero;

            var monitor =
                MonitorFromWindow(
                    hwnd,
                    MONITOR_DEFAULTTONEAREST);

            if (monitor == IntPtr.Zero)
                return IntPtr.Zero;

            var info =
                new MONITORINFO
                {
                    cbSize =
                        Marshal.SizeOf<MONITORINFO>()
                };

            if (!GetMonitorInfo(
                    monitor,
                    ref info))
            {
                return IntPtr.Zero;
            }

            var mmi =
                Marshal.PtrToStructure<MINMAXINFO>(
                    lParam);

            mmi.ptMaxPosition.X =
                info.rcWork.Left -
                info.rcMonitor.Left;

            mmi.ptMaxPosition.Y =
                info.rcWork.Top -
                info.rcMonitor.Top;

            mmi.ptMaxSize.X =
                info.rcWork.Right -
                info.rcWork.Left;

            mmi.ptMaxSize.Y =
                info.rcWork.Bottom -
                info.rcWork.Top;

            mmi.ptMaxTrackSize.X =
                mmi.ptMaxSize.X;

            mmi.ptMaxTrackSize.Y =
                mmi.ptMaxSize.Y;

            // This hook fully replaces WPF's own WM_GETMINMAXINFO handling (handled = true
            // below), which means WPF never gets a chance to translate MinWidth/MinHeight
            // into ptMinTrackSize itself. Without this, the window could be dragged smaller
            // than MinWidth/MinHeight — do that conversion here instead, in physical pixels.
            var dpi = VisualTreeHelper.GetDpi(this);

            if (MinWidth > 0)
            {
                mmi.ptMinTrackSize.X =
                    (int)Math.Ceiling(MinWidth * dpi.DpiScaleX);
            }

            if (MinHeight > 0)
            {
                mmi.ptMinTrackSize.Y =
                    (int)Math.Ceiling(MinHeight * dpi.DpiScaleY);
            }

            Marshal.StructureToPtr(
                mmi,
                lParam,
                false);

            handled = true;

            return IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(
            LayoutKind.Sequential,
            CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(
            IntPtr hwnd,
            uint dwFlags);

        [DllImport(
            "user32.dll",
            CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(
            IntPtr hMonitor,
            ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(
            IntPtr hWnd);

        // Ribbon-first shell (owner direction 2026-12-02): the
        // native ribbon is the single visible menu bar and main
        // navigation; the quick-access bar below it stays visible.
        // Quick-bar Reports selects the matching ribbon tab; it
        // never hides the ribbon or any tab.
        // Keep the ribbon tab strip available, but start with no
        // task selected so the ribbon workspace remains empty until
        // the user explicitly opens a task.
        // The stock RibbonGroup template hard-codes a gloss
        // LinearGradientBrush that ignores Background. Owner rule:
        // the main window is one color, so any gradient chrome
        // inside the ribbon is flattened to the unified shell brush.
        private void FlattenRibbonChrome()
        {
            if (RibbonControl == null)
                return;

            var unified = TryFindResource("ShellUnifiedLightBrush") as Brush;
            if (unified == null)
                return;

            RibbonControl.Background = unified;
            foreach (var child in GetVisualDescendants<FrameworkElement>(RibbonControl))
            {
                switch (child)
                {
                    case RibbonTab tab:
                        tab.Background = unified;
                        break;
                    case RibbonGroup group:
                        group.Background = unified;
                        break;
                    case Border border when border.Background is LinearGradientBrush:
                        border.Background = unified;
                        break;
                    case Panel panel when panel.Background is LinearGradientBrush:
                        panel.Background = unified;
                        break;
                }
            }
        }

        private void CollapseRibbonCaptionRow()
        {
            if (RibbonControl == null)
                return;

            try
            {
                RibbonControl.ApplyTemplate();
                FlattenRibbonChrome();

                foreach (var child in GetVisualDescendants<FrameworkElement>(RibbonControl))
                {
                    if (child is RibbonTab or RibbonGroup or RibbonButton)
                        continue;

                    var typeName = child.GetType().Name;
                    if (typeName is "RibbonTitlePanel" or "RibbonQuickAccessToolBar" or "RibbonApplicationMenu"
                        || child.Name is "PART_TitleHost" or "QatTopHost" or "PART_QatTopHost" or "PART_ApplicationMenu")
                    {
                        child.Visibility = Visibility.Collapsed;
                        child.Height = 0;
                        continue;
                    }

                    if (child is TextBlock tb && string.Equals(tb.Text, Title, StringComparison.Ordinal))
                    {
                        tb.Visibility = Visibility.Collapsed;
                        if (WpfTree.ParentOf(tb) is FrameworkElement parentHost
                            && parentHost is not RibbonTab
                            && parentHost is not RibbonGroup
                            && parentHost is not RibbonButton)
                        {
                            parentHost.Visibility = Visibility.Collapsed;
                            parentHost.Height = 0;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.CollapseRibbonCaptionRow");
            }
        }

        private void ClearRibbonSelection()
        {
            if (RibbonControl == null)
                return;

            foreach (var tab in RibbonControl.Items.OfType<RibbonTab>())
                tab.IsSelected = false;

            RibbonControl.IsMinimized = true;
            _currentTab = string.Empty;
        }

        private void ShowRibbonTab(
            string tabName)
        {
            if (RibbonControl == null)
                return;

            RibbonControl.Visibility = Visibility.Visible;
            if (FindName(tabName) is RibbonTab selectedTab)
            {
                selectedTab.Visibility = Visibility.Visible;
                selectedTab.IsSelected = true;
                RibbonControl.IsDropDownOpen = true;
                _currentTab = tabName;
                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(FlattenRibbonChrome));
            }
        }


        // No-company shell state (owner 2026-12-17): when no company
        // exists/is open, every menu disappears except File, Help and
        // Exit. In File only New (new company) is active; Help/About
        // and Exit stay usable, company-dependent items disabled.
        // Creating/opening a company restores the full menus.
        private bool _noCompanyShell;

        internal System.Threading.Tasks.Task RefreshCompanyShellStateAsync()
        {
            try
            {
                // No database/index query here (Man live
                // 2026-12-31: wait cursor on the main window):
                // this runs on Loaded AND on every Activated, and
                // HasCompaniesAsync opened the company database.
                // A bound current-company code already proves an
                // open company exists; the shell state needs
                // nothing more.
                ApplyCompanyShellState(
                    !string.IsNullOrWhiteSpace(AppState.CurrentCompanyCode));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex,
                    "MWin.RefreshCompanyShellStateAsync");
            }
            return System.Threading.Tasks.Task.CompletedTask;
        }

        internal void ApplyCompanyShellState(bool hasOpenCompany)
        {
            _noCompanyShell = !hasOpenCompany;
            foreach (var tab in RibbonControl.Items.OfType<RibbonTab>())
            {
                var keep = ReferenceEquals(tab, TabFile)
                    || ReferenceEquals(tab, TabHelp)
                    || ReferenceEquals(tab, TabExit);
                tab.Visibility = hasOpenCompany || keep
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                tab.IsEnabled = true;
            }

            if (hasOpenCompany)
            {
                foreach (var button in GetVisualDescendants<RibbonButton>(RibbonControl))
                    button.IsEnabled = true;
                QuickAccessBar.IsEnabled = true;
                return;
            }

            foreach (var button in GetVisualDescendants<RibbonButton>(TabFile))
                button.IsEnabled = ReferenceEquals(button, RibbonNewCompanyButton);

            RibbonLockScreenButton.IsEnabled = false;
            RibbonSwitchCompanyButton.IsEnabled = false;
            RibbonExitTabButton.IsEnabled = true;
            RibbonExitShutdownButton.IsEnabled = true;

            RibbonCheckUpdatesButton.IsEnabled = true;
            RibbonUpdateFromFileButton.IsEnabled = false;
            RibbonHelpDocsButton.IsEnabled = true;
            RibbonTechSupportButton.IsEnabled = true;
            RibbonFeedbackButton.IsEnabled = true;
            RibbonRenewLicenseButton.IsEnabled = true;
            RibbonAboutButton.IsEnabled = true;

            QuickAccessBar.IsEnabled = false;
            TabFile.IsSelected = true;
            _currentTab = TabFile.Name;
        }

        internal void FreezeForCompanySwitch()
        {
            // Recovery/company-switch mode:
            // keep the shell alive, but disable all
            // operational surfaces.
            // Only File ribbon Open and Exit remain usable.

            QuickAccessBar.IsEnabled = false;

            RibbonControl.IsEnabled = true;
            // The File ribbon stays visible during company switch:
            // Open and Exit remain usable while every other tab and
            // File button is disabled below.
            RibbonControl.Visibility = Visibility.Visible;

            foreach (var tab in
                     RibbonControl.Items.OfType<RibbonTab>())
            {
                tab.IsEnabled =
                    ReferenceEquals(tab, TabFile);
            }

            TabFile.Visibility = Visibility.Visible;
            TabFile.IsSelected = true;
            _currentTab = TabFile.Name;

            foreach (var button in
                     GetVisualDescendants<RibbonButton>(TabFile))
            {
                button.IsEnabled =
                    ReferenceEquals(
                        button,
                        RibbonOpenCompanyButton)
                    ||
                    ReferenceEquals(
                        button,
                        RibbonExitButton);
            }

            if (Content is Grid root)
            {
                foreach (UIElement child in root.Children)
                {
                    var row = Grid.GetRow(child);

                    if (row >= 3)
                        child.IsEnabled = false;
                }
            }

            MainStatusBar.IsEnabled = false;
            InternalWindowDock.IsEnabled = false;
        }

        internal void EnterRestoreRecoveryMode() =>
            FreezeForCompanySwitch();

        internal void UnfreezeAfterCompanyLogin()
        {
            QuickAccessBar.IsEnabled = true;
            RibbonControl.IsEnabled = true;
            MainStatusBar.IsEnabled = true;
            InternalWindowDock.IsEnabled = true;

            foreach (var tab in
                     RibbonControl.Items.OfType<RibbonTab>())
            {
                tab.IsEnabled = true;
            }

            foreach (var button in
                     GetVisualDescendants<RibbonButton>(
                         RibbonControl))
            {
                button.IsEnabled = true;
            }

            RibbonControl.Visibility = Visibility.Visible;
            ClearRibbonSelection();

            if (Content is Grid root)
            {
                foreach (UIElement child in root.Children)
                {
                    var row =
                        Grid.GetRow(child);

                    if (row >= 3)
                        child.IsEnabled = true;
                }
            }

            ApplyCompanyShellState(true);
            // Backup-folder scan is file IO on the UI thread;
            // the shell must be movable/closable first.
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(RefreshBackupAlert));
            _ = RefreshRecycleBinBadgeAsync();
        }

        private static IEnumerable<T> GetVisualDescendants<T>(
            DependencyObject root)
            where T : DependencyObject
        {
            if (root == null)
                yield break;

            for (var i = 0;
                 i < VisualTreeHelper.GetChildrenCount(root);
                 i++)
            {
                var child =
                    VisualTreeHelper.GetChild(
                        root,
                        i);

                if (child is T match)
                    yield return match;

                foreach (var descendant in
                         GetVisualDescendants<T>(child))
                {
                    yield return descendant;
                }
            }
        }

        private void OpenAccountCard()
        {
            var window =
                new AccCard
                {
                    Owner = this,
                    WindowStartupLocation =
                        WindowStartupLocation.CenterScreen
                };

            // Modeless (Man 2026-12-30); shell re-activates on close.
            ShouTech.App.Services.WindowActivator.ShowModeless(window, this, ActivateMainWindow);
        }

        private void OnRequestOpenItemCard(
            object? sender,
            EventArgs e) =>
            OpenItemCard();

        private void OpenItemCard()
        {
            try
            {
                foreach (Window open in WpfApp.Current.Windows)
                {
                    if (open is MatCard existing &&
                        existing.IsVisible)
                    {
                        if (existing.WindowState ==
                            WindowState.Minimized)
                        {
                            existing.WindowState =
                                WindowState.Normal;
                        }

                        existing.Activate();
                        existing.Focus();

                        return;
                    }
                }

                var window = new MatCard
                {
                    Owner = this,
                    WindowStartupLocation =
                        WindowStartupLocation.CenterScreen
                };

                window.Show();
                window.Activate();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.xaml.OpenItemCard");
                DlgSvc.Error(this, "Couldn't Open Items card:\n" +
                    ex.Message, "ShouTech ERP");
            }
        }

        private void OpenClassCard()
        {
            try
            {
                foreach (Window w in WpfApp.Current.Windows)
                {
                    if (w is ClsWin existing &&
                        existing.IsVisible)
                    {
                        if (existing.WindowState ==
                            WindowState.Minimized)
                        {
                            existing.WindowState =
                                WindowState.Normal;
                        }

                        existing.Activate();
                        existing.Focus();

                        return;
                    }
                }

                var win = new ClsWin
                {
                    Owner = this,
                    WindowStartupLocation =
                        WindowStartupLocation.CenterScreen
                };

                win.Show();
                win.Activate();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.xaml.OpenClassCard");
                DlgSvc.Error(this, ex.Message, Title);
            }
        }

		private void OpenWarehouseCard()
		{
			foreach (Window w in WpfApp.Current.Windows)
			{
				if (w is WhsWin existing && existing.IsVisible)
				{
					if (existing.WindowState == WindowState.Minimized)
						existing.WindowState = WindowState.Normal;
					existing.Activate();
					existing.Focus();
					return;
				}
			}

			var win = new WhsWin
			{
				Owner = this,
				WindowStartupLocation = WindowStartupLocation.CenterScreen
			};
			win.Show();
			win.Activate();
		}

        private void OnRequestOpenItemDirectory(
            object? sender,
            EventArgs e) =>
            OpenItemDirectory();

        private void OpenItemDirectory()
        {
            // Items directory is search + tree only; class and
            // item cards open as separate windows from its nodes.
            WindowActivator.Show(MatDirWin.CreateDirectory(), this);
        }

        private void OnRequestOpenItemGroups(
            object? sender,
            EventArgs e) =>
            OpenItemGroups();

        private void OpenItemGroups()
        {
            var existing = WpfApp.Current.Windows
                .OfType<MatGroupWin>()
                .FirstOrDefault(window => window.IsVisible);

            if (existing is not null)
            {
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;

                existing.Activate();
                existing.Focus();
                return;
            }

            var window = new MatGroupWin
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };

            window.Show();
            window.Activate();
        }

        private void OpenDataWindow(
            bool exportMode)
        {
            // Step 11 (sweep S-3): the cached window is reactivated ONLY
            // when it is in the REQUESTED mode — DatWin's ModeKey tracks
            // its current mode, including live switches through its
            // in-window mode cards. A visible DatWin in a DIFFERENT mode
            // no longer swallows the request (File → Export used to land
            // on an Import window); a second instance opens in the
            // requested mode, per the central WindowActivator policy.
            var requestedMode = exportMode ? "StructuredExport" : "Import";
            if (_datWindow != null)
            {
                if (_datWindow.IsVisible)
                {
                    if (string.Equals(
                            ((IWindowMode)_datWindow).ModeKey,
                            requestedMode,
                            StringComparison.Ordinal))
                    {
                        if (_datWindow.WindowState ==
                            WindowState.Minimized)
                        {
                            _datWindow.WindowState =
                                WindowState.Normal;
                        }

                        _datWindow.Activate();
                        _datWindow.Focus();

                        return;
                    }

                    // A same-mode instance may already be open beside
                    // the cached different-mode one.
                    if (WindowActivator.TryActivateExisting<DatWin>(requestedMode))
                        return;
                }
                else
                {
                    _datWindow = null;
                }
            }
            else if (WindowActivator.TryActivateExisting<DatWin>(requestedMode))
            {
                return;
            }

            var window =
                new DatWin(exportMode)
                {
                    Owner = this,
                    WindowStartupLocation =
                        WindowStartupLocation.CenterScreen
                };

            _datWindow = window;

            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(
                        _datWindow,
                        window))
                {
                    _datWindow = null;
                }

                ActivateMainWindow();
            };

            ShouTech.App.Services.WindowActivator.Show(window, this);
        }

        private void OpenChartOfAccounts()
        {
            if (_coaWindow != null)
            {
                if (_coaWindow.IsVisible)
                {
                    if (_coaWindow.WindowState ==
                        WindowState.Minimized)
                    {
                        _coaWindow.WindowState =
                            WindowState.Normal;
                    }

                    _coaWindow.Activate();
                    _coaWindow.Focus();

                    return;
                }

                _coaWindow = null;
            }

            var window =
                new CoaWin
                {
                    Owner = this,
                    WindowStartupLocation =
                        WindowStartupLocation.CenterScreen
                };

            _coaWindow = window;

            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(
                        _coaWindow,
                        window))
                {
                    _coaWindow = null;
                }

                ActivateMainWindow();
            };

            window.Show();
            window.Activate();
        }


        private static RibbonTab? FindParentRibbonTab(
            DependencyObject? child)
        {
            while (child != null)
            {
                if (child is RibbonTab tab)
                    return tab;

                child =
                    WpfTree.ParentOf(child);
            }

            return null;
        }

        private void SwitchLanguage(
            string languageCode)
        {
            try
            {
                var code =
                    ShouTech.App.Services
                        .LanguageDirectionService
                        .NormalizeLanguageCode(
                            languageCode);

                if (string.IsNullOrWhiteSpace(code))
                    return;

                // Ribbon picker is the exact live freeze entry
                // point (2026-12-31): close the ribbon dropdown
                // before the relocalize/re-mirror pass so the open
                // popup does not re-measure through the switch,
                // then apply, and persist off the UI thread — the
                // preference save writes two databases and must
                // never hold the window behind a locked schema.
                ShouTech.App.Services.WindowActivator.CloseShellRibbonPopups();
                App.SetApplicationLanguage(code);

                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        var pref = UsrPref.Load();
                        pref.Lang = code;
                        pref.LangSet = true;
                        pref.Save();
                    }
                    catch (Exception exL1743)
                    {
                        AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL1743, "MWin.xaml.SwitchLanguage");
                        // Preference saving is non-critical.
                    }
                });

                // Refresh menu headers on this window
                // after deferred culture switch.
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(
                        RefreshLocalizedText));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.xaml.SwitchLanguage");
                DlgSvc.Warning(null, $"Could not switch language: {ex.Message}", "ShouTech ERP");
            }
        }

        private void OnLanguageArabicClick(
            object sender,
            RoutedEventArgs e) =>
            SwitchLanguage("ar");

        private void OnLanguageEnglishClick(
            object sender,
            RoutedEventArgs e) =>
            SwitchLanguage("en");

        private void OnLanguageFrenchClick(
            object sender,
            RoutedEventArgs e) =>
            SwitchLanguage("fr");

        private void OnLanguageTurkishClick(
            object sender,
            RoutedEventArgs e) =>
            SwitchLanguage("tr");
    }
}