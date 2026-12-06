using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Ribbon;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ShouTech.App.Configuration;
using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.App.ViewModels;
using WpfApp = System.Windows.Application;

using ShouTech.Domain;
namespace ShouTech.App.Views
{
    public partial class MWin : RibbonWindow
    {
        private string _currentTab = string.Empty;

        private CoaWin? _coaWindow;
        private DatWin? _datWindow;
        private BkpWin? _bkpWindow;

        private bool _isClosing;
        private List<QuickAccessEntry>? _quickAccessEntries;
        private List<Button>? _quickAccessPinned;

        private const string RecycleBinLeftPrefKey = "FloatingLeft";
        private const string RecycleBinTopPrefKey = "FloatingTop";
        private Point _recycleBinDragOrigin;
        private Point _recycleBinPositionOrigin;
        private bool _recycleBinDragging;
        private bool _suppressRecycleBinClick;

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
                Loaded += (_, _) =>
                    Dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                        new Action(() =>
                        {
                            ClearRibbonSelection();
                            CollapseRibbonCaptionRow();
                        }));
                Loaded += (_, _) => ApplyShellBehaviorPreferences();
                if (RibbonControl != null)
                {
                    RibbonControl.Loaded += (_, _) => CollapseRibbonCaptionRow();
                    RibbonControl.SizeChanged += (_, _) => CollapseRibbonCaptionRow();
                }
                _ = RefreshRecycleBinBadgeAsync();

                SourceInitialized += OnSourceInitialized;

                ApplyWindowPreferences();

                if (DataContext is MainShVM viewModel)
                {
                    viewModel.DockedWindows.CollectionChanged +=
                        OnDockedWindowsChanged;

                    viewModel.RequestOpenMaterialCard +=
                        OnRequestOpenMaterialCard;

                    viewModel.RequestOpenMaterialGroups +=
                        OnRequestOpenMaterialGroups;
                }

                SizeChanged += OnMainWindowSizeChanged;

                // The main shell always opens maximized.
                WindowState = WindowState.Maximized;

                ApplyUiDirection();
                UpdateWindowChromeState();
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

                BaseWin.ApplyAutomationNames(this);

                AppServiceHost.Localization.LanguageChanged +=
                    OnLanguageChanged;

                StateChanged += OnWindowStateChanged;

                Closed += (_, _) =>
                {
                    AppServiceHost.Localization.LanguageChanged -=
                        OnLanguageChanged;

                    if (DataContext is MainShVM vm)
                    {
                        vm.DockedWindows.CollectionChanged -=
                            OnDockedWindowsChanged;

                        vm.RequestOpenMaterialCard -=
                            OnRequestOpenMaterialCard;

                        vm.RequestOpenMaterialGroups -=
                            OnRequestOpenMaterialGroups;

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
                MessageBox.Show(
                    this,
                    message,
                    Loc.Get("Application.Error", "Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void OnHelpPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.IsRepeat)
                return;

            var modifiers = Keyboard.Modifiers;
            if (e.Key == Key.P &&
                (modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) ==
                (ModifierKeys.Control | ModifierKeys.Shift))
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
                help.ShowDialog();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MWin.F1Help");
            }
        }

        private sealed class PaletteCommand
        {
            public required string Key { get; init; }
            public required string Title { get; init; }
            public required RibbonButton Button { get; init; }
        }

        private void ShowCommandPalette()
        {
            try
            {
                var commands = new List<PaletteCommand>();
                var pending = new Stack<DependencyObject>();
                var visited = new HashSet<DependencyObject>();
                pending.Push(RibbonControl);

                while (pending.Count > 0)
                {
                    var current = pending.Pop();
                    if (!visited.Add(current))
                        continue;

                    if (current is RibbonButton button)
                    {
                        var key = LocProps.GetKey(button);
                        if (!string.IsNullOrWhiteSpace(key) &&
                            button.IsEnabled &&
                            !commands.Any(x => string.Equals(x.Key, key, StringComparison.Ordinal)))
                        {
                            var title = Loc.Get(key);
                            if (string.IsNullOrWhiteSpace(title) || title == key)
                                title = AutomationProperties.GetName(button);
                            if (!string.IsNullOrWhiteSpace(title))
                                commands.Add(new PaletteCommand
                                {
                                    Key = key,
                                    Title = title,
                                    Button = button
                                });
                        }
                    }

                    foreach (var child in LogicalTreeHelper.GetChildren(current))
                    {
                        if (child is DependencyObject node)
                            pending.Push(node);
                    }
                }

                if (commands.Count == 0)
                    return;

                var dialog = new Window
                {
                    Owner = this,
                    Title = Loc.Get("Common.Search"),
                    Width = 560,
                    Height = 500,
                    MinWidth = 420,
                    MinHeight = 320,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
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
                layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

                var search = new TextBox
                {
                    Height = 36,
                    Margin = new Thickness(0, 0, 0, 10),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    FontFamily = FontFamily,
                    FontSize = FontSize
                };
                AutomationProperties.SetName(search, Loc.Get("Common.Search"));
                search.SetResourceReference(Control.BackgroundProperty, "SurfaceSecondaryBrush");
                search.SetResourceReference(Control.ForegroundProperty, "TextBrush");

                var results = new ListBox
                {
                    DisplayMemberPath = nameof(PaletteCommand.Title),
                    FontFamily = FontFamily,
                    FontSize = FontSize,
                    BorderThickness = new Thickness(1)
                };
                results.SetResourceReference(Control.BackgroundProperty, "SurfaceSecondaryBrush");
                results.SetResourceReference(Control.ForegroundProperty, "TextBrush");
                Grid.SetRow(results, 1);
                layout.Children.Add(search);
                layout.Children.Add(results);

                AutomationProperties.SetName(results, Loc.Get("Common.Search"));
                dialog.Content = layout;

                void RefreshResults()
                {
                    var query = search.Text.Trim();
                    var filtered = commands
                        .Where(x => query.Length == 0 ||
                            x.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                            x.Key.Contains(query, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
                        .ToList();
                    results.ItemsSource = filtered;
                    if (filtered.Count > 0)
                        results.SelectedIndex = 0;
                }

                void OpenSelected()
                {
                    if (results.SelectedItem is not PaletteCommand selected ||
                        !selected.Button.IsEnabled)
                        return;

                    dialog.Close();
                    OnRibbonButtonClick(selected.Button, new RoutedEventArgs());
                }

                search.TextChanged += (_, _) => RefreshResults();
                search.PreviewKeyDown += (_, keyEvent) =>
                {
                    if (keyEvent.Key == Key.Down && results.Items.Count > 0)
                    {
                        results.SelectedIndex = Math.Min(results.SelectedIndex + 1, results.Items.Count - 1);
                        results.ScrollIntoView(results.SelectedItem);
                        keyEvent.Handled = true;
                    }
                    else if (keyEvent.Key == Key.Up && results.Items.Count > 0)
                    {
                        results.SelectedIndex = Math.Max(results.SelectedIndex - 1, 0);
                        results.ScrollIntoView(results.SelectedItem);
                        keyEvent.Handled = true;
                    }
                    else if (keyEvent.Key == Key.Enter)
                    {
                        OpenSelected();
                        keyEvent.Handled = true;
                    }
                    else if (keyEvent.Key == Key.Escape)
                    {
                        dialog.Close();
                        keyEvent.Handled = true;
                    }
                };
                results.MouseDoubleClick += (_, _) => OpenSelected();
                results.PreviewKeyDown += (_, keyEvent) =>
                {
                    if (keyEvent.Key == Key.Enter)
                    {
                        OpenSelected();
                        keyEvent.Handled = true;
                    }
                    else if (keyEvent.Key == Key.Escape)
                    {
                        dialog.Close();
                        keyEvent.Handled = true;
                    }
                };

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
			if (RootBorder == null)
				return;

			RootBorder.CornerRadius =
				WindowState == WindowState.Maximized
					? new CornerRadius(0)
					: new CornerRadius(14);

			UpdateWindowChromeState();
		}

        private void OnAccentPickerClick(
            object sender,
            RoutedEventArgs e)
        {
            var menu = new ContextMenu
            {
                FlowDirection = FlowDirection,
                PlacementTarget = AccentPickerButton,
                Placement =
                    System.Windows.Controls.Primitives.PlacementMode.Bottom
            };

            var visual = AppHost.Visual;

            foreach (var accent in VisuId.AvailableAccents)
            {
                var colorBrush = new SolidColorBrush(
                    (Color)ColorConverter.ConvertFromString(
                        accent.Primary));

                colorBrush.Freeze();

                var iconBorder = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(3),
                    BorderBrush =
                        new SolidColorBrush(
                            Color.FromRgb(
                                0x55,
                                0x55,
                                0x55)),
                    BorderThickness = new Thickness(1),
                    Background = colorBrush
                };

                var item = new MenuItem
                {
                    Header = accent.Display,
                    Icon = iconBorder,
                    Tag = accent.Key
                };

                // Mark the current accent.
                if (string.Equals(
                        accent.Key,
                        visual.GetCurrentAccent(),
                        StringComparison.OrdinalIgnoreCase))
                {
                    item.FontWeight = FontWeights.Bold;
                }

                item.Click += (s, _) =>
                {
                    visual.SetAccent(accent.Key);
                    menu.IsOpen = false;
                };

                menu.Items.Add(item);
            }

            menu.IsOpen = true;
        }

        private void OnMainWindowSizeChanged(
            object sender,
            SizeChangedEventArgs e)
        {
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
            try
            {
                LangDirSv.ApplyToWindow(this);
            }
            catch (Exception exL237)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL237, "MWin.xaml.OnLanguageChanged");
                // Non-fatal.
            }

            ApplyUiDirection();
            RefreshLocalizedText();
            RefreshBackupAlert();

            try
            {
                UiLoczr.ApplyToWindow(this);
            }
            catch (Exception exL249)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL249, "MWin.xaml.OnLanguageChanged");
                // Non-fatal.
            }

            BaseWin.ApplyAutomationNames(this);
            ShellContext.SyncAllInternalWindowsWithMainWindow(this);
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
                    var today = DateTime.Today;
                    HijriDateText.Text =
                        $"{hijri.GetDayOfMonth(today)} {hijri.GetMonth(today)} {hijri.GetYear(today)} AH";
                }
            }
            // Trial days-left stays visible in the shell while the
            // 15-day trial runs (licensing build).
            if (TrialStatusItem != null)
            {
                var entitlements = AppHost.Entitlements;
                var showTrial = entitlements?.Current.IsTrial == true;
                TrialStatusItem.Visibility = showTrial ? Visibility.Visible : Visibility.Collapsed;
                if (showTrial)
                    TrialDaysText.Text = Loc.Get("License.TrialDaysLeft", "Trial: {0} days left")
                        .Replace("{0}", entitlements!.TrialDaysRemaining.ToString(System.Globalization.CultureInfo.CurrentCulture), StringComparison.Ordinal);
            }
            RefreshBackupAlert();
            if (pref.AutoLockMinutes <= 0)
                return;
            var lastInput = DateTime.UtcNow;
            PreviewMouseMove += (_, _) => lastInput = DateTime.UtcNow;
            PreviewKeyDown += (_, _) => lastInput = DateTime.UtcNow;
            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(30)
            };
            timer.Tick += async (_, _) =>
            {
                if (DateTime.UtcNow - lastInput < TimeSpan.FromMinutes(pref.AutoLockMinutes))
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
                lastInput = DateTime.UtcNow;
                timer.Start();
            };
            timer.Start();
            Closed += (_, _) => timer.Stop();
        }

        private void RecycleBinLayer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ClampRecycleBinPosition())
                SaveRecycleBinPosition();
            UpdateRecycleBinVisibility();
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
                    System.Globalization.CultureInfo.InvariantCulture, out var top))
            {
                Canvas.SetLeft(RecycleBinCornerButton, left);
                Canvas.SetTop(RecycleBinCornerButton, top);
            }
            else
            {
                PositionRecycleBinAtDefault();
            }

            ClampRecycleBinPosition();
            UpdateRecycleBinVisibility();
        }

        private void PositionRecycleBinAtDefault()
        {
            if (RecycleBinLayer is null || RecycleBinCornerButton is null)
                return;

            var width = RecycleBinLayer.ActualWidth;
            var height = RecycleBinLayer.ActualHeight;
            if (width <= 0 || height <= 0)
                return;

            var buttonWidth = RecycleBinCornerButton.ActualWidth > 0
                ? RecycleBinCornerButton.ActualWidth
                : RecycleBinCornerButton.Width;
            var buttonHeight = RecycleBinCornerButton.ActualHeight > 0
                ? RecycleBinCornerButton.ActualHeight
                : RecycleBinCornerButton.Height;
            var left = IsArabicUi() ? 24 : Math.Max(24, width - buttonWidth - 24);
            var top = Math.Max(8, height - buttonHeight - 12);
            Canvas.SetLeft(RecycleBinCornerButton, left);
            Canvas.SetTop(RecycleBinCornerButton, top);
            RecycleBinCornerButton.FlowDirection = FlowDirection.LeftToRight;
        }

        private bool ClampRecycleBinPosition()
        {
            if (RecycleBinLayer is null || RecycleBinCornerButton is null)
                return false;

            var width = RecycleBinLayer.ActualWidth;
            var height = RecycleBinLayer.ActualHeight;
            if (width <= 0 || height <= 0)
                return false;

            var buttonWidth = RecycleBinCornerButton.ActualWidth > 0
                ? RecycleBinCornerButton.ActualWidth
                : RecycleBinCornerButton.Width;
            var buttonHeight = RecycleBinCornerButton.ActualHeight > 0
                ? RecycleBinCornerButton.ActualHeight
                : RecycleBinCornerButton.Height;
            var oldLeft = Canvas.GetLeft(RecycleBinCornerButton);
            var oldTop = Canvas.GetTop(RecycleBinCornerButton);
            if (double.IsNaN(oldLeft) || double.IsInfinity(oldLeft) ||
                double.IsNaN(oldTop) || double.IsInfinity(oldTop))
            {
                PositionRecycleBinAtDefault();
                oldLeft = Canvas.GetLeft(RecycleBinCornerButton);
                oldTop = Canvas.GetTop(RecycleBinCornerButton);
            }

            var left = Math.Clamp(oldLeft, 0, Math.Max(0, width - buttonWidth));
            var top = Math.Clamp(oldTop, 0, Math.Max(0, height - buttonHeight));
            Canvas.SetLeft(RecycleBinCornerButton, left);
            Canvas.SetTop(RecycleBinCornerButton, top);
            RecycleBinCornerButton.FlowDirection = FlowDirection.LeftToRight;
            return Math.Abs(left - oldLeft) > 0.5 || Math.Abs(top - oldTop) > 0.5;
        }

        private void UpdateRecycleBinVisibility()
        {
            if (RecycleBinLayer is null || RecycleBinCornerButton is null)
                return;

            var width = RecycleBinLayer.ActualWidth;
            var height = RecycleBinLayer.ActualHeight;
            var buttonWidth = RecycleBinCornerButton.ActualWidth > 0
                ? RecycleBinCornerButton.ActualWidth
                : RecycleBinCornerButton.Width;
            var buttonHeight = RecycleBinCornerButton.ActualHeight > 0
                ? RecycleBinCornerButton.ActualHeight
                : RecycleBinCornerButton.Height;

            RecycleBinCornerButton.Visibility =
                width >= buttonWidth && height >= buttonHeight
                    ? Visibility.Visible
                    : Visibility.Collapsed;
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

            Canvas.SetLeft(RecycleBinCornerButton, _recycleBinPositionOrigin.X + deltaX);
            Canvas.SetTop(RecycleBinCornerButton, _recycleBinPositionOrigin.Y + deltaY);
            ClampRecycleBinPosition();
            e.Handled = true;
        }

        private void RecycleBin_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_recycleBinDragging || RecycleBinCornerButton is null)
                return;

            _recycleBinDragging = false;
            RecycleBinCornerButton.ReleaseMouseCapture();
            ClampRecycleBinPosition();
            SaveRecycleBinPosition();
            _suppressRecycleBinClick = true;
            e.Handled = true;
        }

        private string RecycleBinPreferenceScope()
        {
            var company = AppState.CurrentCompanyCode ?? "no-company";
            var user = AppState.CurrentUser?.Username ?? "anonymous";
            return $"{company}/{user}/MWin";
        }

        private void SaveRecycleBinPosition()
        {
            if (RecycleBinCornerButton is null)
                return;

            var culture = System.Globalization.CultureInfo.InvariantCulture;
            WinPref.SaveValue(
                RecycleBinPreferenceScope(),
                RecycleBinLeftPrefKey,
                Canvas.GetLeft(RecycleBinCornerButton).ToString("R", culture));
            WinPref.SaveValue(
                RecycleBinPreferenceScope(),
                RecycleBinTopPrefKey,
                Canvas.GetTop(RecycleBinCornerButton).ToString("R", culture));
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

        private void InitializeRecycleBinPosition()
        {
            if (RecycleBinLayer is null || RecycleBinCornerButton is null)
                return;

            PositionRecycleBinForViewport();
            UpdateRecycleBinVisibility();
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
                if (ReferenceEquals(button, QuickRecycleBinButton) || ReferenceEquals(button, AccentPickerButton))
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
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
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
                    MessageBox.Show(this, info.Message, Title, MessageBoxButton.OK, MessageBoxImage.Information);
                }

                // Quick routes whose ribbon counterparts are
                // special-cased in OnRibbonButtonClick open the same
                // real window here, not a router fallback.
                if (string.Equals(actionKey, "Inventory.MaterialCard", StringComparison.Ordinal))
                {
                    OpenMaterialCard();
                    return;
                }

                if (string.Equals(actionKey, "Tools.Backup", StringComparison.Ordinal))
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

        private async void OnRecycleBinClick(object sender, RoutedEventArgs e)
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
                bin.ShowDialog();
                await RefreshRecycleBinBadgeAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.xaml.OnRecycleBinClick");
                MessageBox.Show(
                    this,
                    ex.Message,
                    "Recycle Bin",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _recycleBinOpen = false;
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

                var days = (int)Math.Floor((DateTime.UtcNow - newest).TotalDays);
                BackupAlertText.Text = Loc.Get("Options.BackupStale", "Warning: the last backup is more than 7 days old.");
                BackupAlertStatusItem.Visibility = days > 7 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.xaml.RefreshBackupAlert");
                BackupAlertStatusItem.Visibility = Visibility.Collapsed;
            }
        }

        private async Task RefreshRecycleBinBadgeAsync()
        {
            try
            {
                var company = AppState.CurrentCompanyCode ?? string.Empty;
                var count = await RecycleBinSvc.CountAsync(company).ConfigureAwait(true);

                var tooltip = count > 0
                    ? string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        "Recycle bin — {0} item(s). Click to restore or permanently delete.",
                        count)
                    : "Recycle bin — empty. Soft-deleted master data appears here.";

                if (RecycleBinButton != null)
                    RecycleBinButton.ToolTip = tooltip;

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

        private void OnTitleBarMouseLeftButtonDown(
            object sender,
            MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
                return;

            if (e.OriginalSource is DependencyObject source &&
                FindAncestor<Button>(source) is not null)
            {
                return;
            }

            var pointer = e.GetPosition(this);

            if (e.ClickCount == 2)
            {
                ToggleWindowState();
                return;
            }

            // Match native Windows behavior:
            // dragging the title area of a maximized window
            // restores it and keeps the pointer attached.
            if (WindowState == WindowState.Maximized)
            {
                var screenPoint = PointToScreen(pointer);
                var restore = RestoreBounds;

                var restoreWidth =
                    restore.Width > 0
                        ? restore.Width
                        : 1200;

                var restoreHeight =
                    restore.Height > 0
                        ? restore.Height
                        : 700;

                var ratioX =
                    ActualWidth > 0
                        ? pointer.X / ActualWidth
                        : 0.5;

                var grabY =
                    Math.Max(
                        0,
                        Math.Min(pointer.Y, 34));

                WindowState = WindowState.Normal;

                Width = restoreWidth;
                Height = restoreHeight;

                Left =
                    screenPoint.X -
                    (restoreWidth * ratioX);

                Top =
                    screenPoint.Y -
                    grabY;
            }

            try
            {
                DragMove();
            }
            catch (InvalidOperationException exL468)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, exL468, "MWin.xaml.OnTitleBarMouseLeftButtonDown");
                // DragMove can fail during shutdown
                // or a state transition.
            }
        }

        private static T? FindAncestor<T>(
            DependencyObject? element)
            where T : DependencyObject
        {
            var current = element;

            while (current is not null)
            {
                if (current is T match)
                    return match;

                current =
                    VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        private void OnMinimizeClick(
            object sender,
            RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void OnMaximizeClick(
            object sender,
            RoutedEventArgs e)
        {
            ToggleWindowState();
        }

        private void OnCloseClick(
            object sender,
            RoutedEventArgs e)
        {
            Close();
        }

        // Options -> Behavior: ConfirmOnExit governs leaving the
        // program (close button, Alt+X, system close alike).
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (UsrPref.Load().ConfirmOnExit
                && MessageBox.Show(this,
                    (WpfApp.Current as App)?.Localization?.GetString("Options.ConfirmExitPrompt")
                        ?? "Options.ConfirmExitPrompt",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            base.OnClosing(e);
        }

        private void ToggleWindowState()
        {
            WindowState =
                WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;

            UpdateWindowChromeState();
        }

        private void UpdateWindowChromeState()
        {
            if (MaximizeButton == null)
                return;

            var maximized =
                WindowState == WindowState.Maximized;

            MaximizeButton.Content =
                maximized
                    ? "❐"
                    : "□";

            MaximizeButton.ToolTip =
                maximized
                    ? "Restore"
                    : "Maximize";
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

        private void OnRibbonButtonClick(
            object sender,
            RoutedEventArgs e)
        {
            if (sender is not RibbonButton button)
                return;

            // License navigation guard (LIC-8002): a module outside
            // the license is announced once per session with its
            // cataloged message; the window still opens view-only.
            var noticeModule = NavGate.ModuleRequiringNotice(LocProps.GetKey(button));
            if (noticeModule is not null)
            {
                var info = AppHost.Errors.Resolve(ErrorCodes.ModuleNotLicensed);
                MessageBox.Show(this, info.Message, Title, MessageBoxButton.OK, MessageBoxImage.Information);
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
                var options = new OptWin { Owner = this };
                options.ShowDialog();
                return;
            }

            // =====================================================
            // Backup
            // =====================================================

            if (ReferenceEquals(
                    button,
                    RibbonBackupButton))
            {
                OpenBackupWindow();
                return;
            }

            // =====================================================
            // Restore Backup
            // =====================================================

            if (ReferenceEquals(
                    button,
                    RibbonRestoreBackupButton))
            {
                OpenBackupWindow();
                return;
            }

            // =====================================================
            // Category Card (Inventory)
            // =====================================================

            if (ReferenceEquals(
                    button,
                    RibbonCategoryCardButton))
            {
                OpenCategoryCard();
                return;
            }

			// =====================================================
            // Warehouse card(Inventory)
            // =====================================================
			
			if (ReferenceEquals(
					button,
					RibbonWarehouseCardButton))
			{
				OpenWarehouseCard();
				return;
			}
			

            // =====================================================
            // Chart of Accounts
            // =====================================================

            if (ReferenceEquals(
                    button,
                    RibbonChartOfAccountsButton))
            {
                OpenChartOfAccounts();
                return;
            }

            // =====================================================
            // Account Card
            // =====================================================

            if (ReferenceEquals(
                    button,
                    RibbonAccountCardButton))
            {
                OpenAccountCard();
                return;
            }

            // =====================================================
            // Material Card (Inventory)
            // =====================================================

            if (ReferenceEquals(
                    button,
                    RibbonMaterialCardButton))
            {
                OpenMaterialCard();
                return;
            }

            // =====================================================
            // Material Groups (Inventory)
            // =====================================================

            if (ReferenceEquals(
                    button,
                    RibbonMaterialGroupsButton))
            {
                OpenMaterialGroups();
                return;
            }

            if (ReferenceEquals(
                    button,
                    RibbonMaterialTreeButton))
            {
                OpenMaterialDirectory();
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
                    "Inventory.TransferMaterial",
                    StringComparison.Ordinal))
            {
                MatMergeWin.Open(this);
                return;
            }

            // =====================================================
            // Import
            // =====================================================

            if (ReferenceEquals(
                    button,
                    RibbonImportDataButton))
            {
                OpenDataWindow(
                    exportMode: false);

                return;
            }

            // =====================================================
            // Export
            // =====================================================

            if (ReferenceEquals(
                    button,
                    RibbonExportDataButton))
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

            _bkpWindow = new BkpWin
            {
                Owner = this,
                WindowStartupLocation =
                    WindowStartupLocation.CenterOwner
            };

            _bkpWindow.Closed += (_, _) =>
            {
                _bkpWindow = null;
                RefreshBackupAlert();
                ActivateMainWindow();
            };

            _bkpWindow.Show();
            _bkpWindow.Activate();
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
        private void CollapseRibbonCaptionRow()
        {
            if (RibbonControl == null)
                return;

            try
            {
                RibbonControl.ApplyTemplate();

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
                        if (VisualTreeHelper.GetParent(tb) is FrameworkElement parentHost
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
            }
        }

        internal void FreezeForCompanySwitch()
        {
            // Recovery/company-switch mode:
            // keep the shell alive, but disable all
            // operational surfaces.
            // Only File ribbon Open and Exit remain usable.

            MinimizeButton.IsEnabled = false;
            MaximizeButton.IsEnabled = false;
            CloseButton.IsEnabled = false;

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
            MinimizeButton.IsEnabled = true;
            MaximizeButton.IsEnabled = true;
            CloseButton.IsEnabled = true;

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

            RefreshBackupAlert();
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
                        WindowStartupLocation.CenterOwner
                };

            // AccCard is modal.
            // When it closes, restore MWin as the active shell.
            window.ShowDialog();

            ActivateMainWindow();
        }

        private void OnRequestOpenMaterialCard(
            object? sender,
            EventArgs e) =>
            OpenMaterialCard();

        private void OpenMaterialCard()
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
                        WindowStartupLocation.CenterOwner
                };

                window.Show();
                window.Activate();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.xaml.OpenMaterialCard");
                MessageBox.Show(
                    this,
                    "Couldn't Open Materials card:\n" +
                    ex.Message,
                    "ShouTech ERP",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void OpenCategoryCard()
        {
            try
            {
                foreach (Window w in WpfApp.Current.Windows)
                {
                    if (w is CatWin existing &&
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

                var win = new CatWin
                {
                    Owner = this,
                    WindowStartupLocation =
                        WindowStartupLocation.CenterOwner
                };

                win.Show();
                win.Activate();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ShellOperationFailed, ex, "MWin.xaml.OpenCategoryCard");
                MessageBox.Show(
                    this,
                    ex.Message,
                    Title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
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
				WindowStartupLocation = WindowStartupLocation.CenterOwner
			};
			win.Show();
			win.Activate();
		}

        private void OnRequestOpenMaterialDirectory(
            object? sender,
            EventArgs e) =>
            OpenMaterialDirectory();

        private void OpenMaterialDirectory()
        {
            // One-window mode identity: a visible tree-only directory
            // must not satisfy a request for the directory + card.
            WindowActivator.Show(new MatDirWin(), this);
        }

        private void OnRequestOpenMaterialGroups(
            object? sender,
            EventArgs e) =>
            OpenMaterialGroups();

        private void OpenMaterialGroups()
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
                WindowStartupLocation = WindowStartupLocation.CenterOwner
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
                        WindowStartupLocation.CenterOwner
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

            window.Show();
            window.Activate();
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
                        WindowStartupLocation.CenterOwner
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
                    VisualTreeHelper.GetParent(child);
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

                // Apply language safely
                // (culture + resources + deferred UI).
                App.SetApplicationLanguage(code);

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
                MessageBox.Show(
                    $"Could not switch language: {ex.Message}",
                    "ShouTech ERP",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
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