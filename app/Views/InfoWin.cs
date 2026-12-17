using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// The global Information Window (INFO_WINDOW_STUDY): one modeless
/// singleton that shows the property sheet of whatever entity the user
/// has selected anywhere in the program. Opened with F9 from any
/// BaseWin window (the host publishes its selection through
/// IInfoContextProvider), with the shell status-bar button, or with
/// the POS screen's labelled button. In Follow mode it tracks the
/// latest published selection live; Pin freezes the current entity.
/// The visible properties are configured PER ENTITY TYPE from the
/// checkbox menu that opens on right-click over the window's header
/// (the Phenix pattern) or from the Properties button, and persist
/// per user through WinPref (InfoSvc). Every value comes from
/// InfoSvc — the system's own stores, no parallel computation.
/// </summary>
public sealed class InfoWin : BaseWin
{
    private static InfoWin? _instance;
    private static int _exclusiveWindowDepth;
    private static bool _restoreAfterExclusiveWindow;

    private readonly Border _header = new();
    private readonly TextBlock _kindLabel = new();
    private readonly TextBlock _titleLabel = new();
    private readonly TextBlock _subtitleLabel = new();
    private readonly StackPanel _rows = new();
    private readonly TextBlock _message = new();
    private readonly CheckBox _chkFollow = new();
    private readonly CheckBox _chkPin = new();
    private readonly Button _btnProperties = new();
    private readonly Button _btnRefresh = new();
    private readonly Button _btnClose = new();

    private InfoRef? _ref;
    private InfoContext? _context;

    private InfoWin()
    {
        Width = 460;
        Height = 620;
        Topmost = true;
        ShowInTaskbar = false;
        MinWidth = 340;
        MinHeight = 320;
        BuildUi();
        ApplyLocalizedText();
        InfoContextHub.SelectionPublished += OnSelectionPublished;
        Closed += (_, _) =>
        {
            InfoContextHub.SelectionPublished -= OnSelectionPublished;
            if (ReferenceEquals(_instance, this))
                _instance = null;
        };
        ShowEmpty();
    }

    /// <summary>Opens (or reuses) the window on the given entity.</summary>
    public static void ShowFor(InfoRef reference, InfoContext? context, Window? owner)
    {
        var window = GetOrCreate(owner);
        window.SetRef(reference, context);
        if (_exclusiveWindowDepth > 0)
            return;
        if (!window.IsVisible)
            window.Show();
        window.Topmost = true;
        window.Activate();
    }

    /// <summary>Opens the window on the last published selection, if any.</summary>
    public static void ShowLast(Window? owner)
    {
        var window = GetOrCreate(owner);
        if (window._ref is null && InfoContextHub.LastRef is { } last)
            window.SetRef(last, InfoContextHub.LastContext);
        if (_exclusiveWindowDepth > 0)
            return;
        if (!window.IsVisible)
            window.Show();
        window.Topmost = true;
        window.Activate();
    }

    private static InfoWin GetOrCreate(Window? owner)
    {
        if (_instance is { IsLoaded: true })
            return _instance;
        _instance = new InfoWin();
        return _instance;
    }

    /// <summary>
    /// Temporarily hides the global information window while an exclusive
    /// startup, company, or backup workflow is active. It is restored when
    /// that workflow closes, unless the user closed it in the meantime.
    /// </summary>
    public static void SuspendForExclusiveWindow(Window exclusiveWindow)
    {
        if (_instance is { IsVisible: true })
        {
            _restoreAfterExclusiveWindow = true;
            _instance.Hide();
        }

        _exclusiveWindowDepth++;
        var resumed = false;
        void Resume()
        {
            if (resumed) return;
            resumed = true;
            _exclusiveWindowDepth = Math.Max(0, _exclusiveWindowDepth - 1);
            if (_exclusiveWindowDepth == 0)
            {
                if (_restoreAfterExclusiveWindow && _instance is { IsLoaded: true } info)
                {
                    _restoreAfterExclusiveWindow = false;
                    info.Topmost = true;
                    info.Show();
                }
                else if (_instance is null)
                {
                    _restoreAfterExclusiveWindow = false;
                }
            }
        }

        exclusiveWindow.Closed += (_, _) => Resume();
    }

    private void OnSelectionPublished(InfoRef? reference, InfoContext? context)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnSelectionPublished(reference, context)));
            return;
        }
        if (reference is null)
            return;
        if (_chkFollow.IsChecked == true && _chkPin.IsChecked != true)
            SetRef(reference, context);
    }

    private void SetRef(InfoRef reference, InfoContext? context)
    {
        _ref = reference;
        _context = context;
        RefreshSheet();
    }

    private void ShowEmpty()
    {
        _kindLabel.Text = string.Empty;
        _titleLabel.Text = L("InfoWin.NoSelection", "Select an item in any window, then press F9.");
        _subtitleLabel.Text = string.Empty;
        _rows.Children.Clear();
        _message.Text = string.Empty;
    }

    private void RefreshSheet()
    {
        if (_ref is null)
        {
            ShowEmpty();
            return;
        }
        _rows.Children.Clear();
        _message.Text = string.Empty;
        try
        {
            var sheet = InfoSvc.Resolve(_ref, _context);
            _kindLabel.Text = L($"InfoWin.Kind.{sheet.Kind}", sheet.Kind.ToString());
            _titleLabel.Text = sheet.Title;
            _subtitleLabel.Text = sheet.Subtitle ?? string.Empty;
            var visible = InfoSvc.LoadVisibleKeys(sheet.Kind);
            var properties = sheet.Properties.ToDictionary(p => p.Key, StringComparer.Ordinal);
            foreach (var key in visible)
                if (properties.TryGetValue(key, out var property))
                    AddRow(property, 0);
            if (visible.Count == 0)
                _message.Text = L("InfoWin.NoProperties", "No properties are selected. Open Properties to choose what to show.");
        }
        catch (AppError ex) when (ex.Code == ErrorCodes.InfoEntityNotFound)
        {
            _kindLabel.Text = string.Empty;
            _titleLabel.Text = L("InfoWin.NotFound", "The selected item no longer exists.");
            _subtitleLabel.Text = string.Empty;
        }
        catch (AppError ex) when (ex.Code == ErrorCodes.InfoLoadFailed)
        {
            // InfoSvc already reported the failure with its catalog code.
            _message.Text = L("InfoWin.LoadFailed", "The information could not be loaded.");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InfoWin.RefreshSheet");
            _message.Text = L("InfoWin.LoadFailed", "The information could not be loaded.");
        }
    }

    private void AddRow(InfoProperty property, int indent)
    {
        var grid = new Grid { Margin = new Thickness(indent * 18, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = L($"InfoWin.Prop.{_ref!.Kind}.{property.Key}", property.Key),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryBrush");
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var value = new TextBlock
        {
            Text = FormatValue(property),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);

        _rows.Children.Add(grid);
        if (property.Children is { Count: > 0 } children)
            foreach (var child in children)
                AddRow(child, indent + 1);
    }

    private static string FormatValue(InfoProperty property)
    {
        if (property.Format == InfoFormat.Date && property.Text is { } dateText
            && DateTime.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateValue))
            return dateValue.ToString("d", CultureInfo.CurrentCulture);
        if (property.Text is not null)
            return property.Text;
        var number = property.Number ?? 0m;
        return property.Format switch
        {
            InfoFormat.Qty => number.ToString("N3", CultureInfo.CurrentCulture),
            InfoFormat.Money => number.ToString("N2", CultureInfo.CurrentCulture),
            InfoFormat.Count => number.ToString("N0", CultureInfo.CurrentCulture),
            InfoFormat.Percent => number.ToString("N1", CultureInfo.CurrentCulture) + "%",
            InfoFormat.YesNo => number != 0m ? L("Buttons.Yes", "Yes") : L("Buttons.No", "No"),
            InfoFormat.MoneySide => FormatMoneySide(number),
            _ => number.ToString("N2", CultureInfo.CurrentCulture)
        };
    }

    private static string FormatMoneySide(decimal number)
    {
        var magnitude = Math.Abs(number).ToString("N2", CultureInfo.CurrentCulture);
        if (number > 0m)
            return $"{magnitude} {L("InfoWin.Side.Debit", "Debit")}";
        if (number < 0m)
            return $"{magnitude} {L("InfoWin.Side.Credit", "Credit")}";
        return $"{magnitude} {L("InfoWin.Side.Balanced", "Balanced")}";
    }

    /// <summary>
    /// Configures the current entity's visible properties, including
    /// selection and display order, and persists them per user/company.
    /// </summary>
    private void ShowPropertiesDialog()
    {
        if (_ref is null)
            return;

        var kind = _ref.Kind;
        var visible = new HashSet<string>(InfoSvc.LoadVisibleKeys(kind), StringComparer.Ordinal);
        var defaults = new HashSet<string>(InfoSvc.DefaultVisibleKeys(kind), StringComparer.Ordinal);
        var dialog = new Window
        {
            Title = L("InfoWin.Properties", "Properties"),
            Width = 460,
            Height = 580,
            MinWidth = 360,
            MinHeight = 360,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false,
            FlowDirection = FlowDirection,
            FontFamily = FontFamily,
            FontSize = FontSize,
            Background = Background,
            Foreground = Foreground
        };

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var hint = new TextBlock
        {
            Text = L("InfoWin.OrderHint", "Select the properties to show, then use Move up and Move down to change their order."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 2, 2, 10)
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryBrush");
        Grid.SetRow(hint, 0);
        root.Children.Add(hint);

        var list = new ListBox { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var key in InfoSvc.PropertyKeys(kind))
        {
            var check = new CheckBox
            {
                Content = L($"InfoWin.Prop.{kind}.{key}", key),
                IsChecked = visible.Contains(key),
                Tag = key,
                Padding = new Thickness(4, 3, 4, 3),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            check.PreviewMouseLeftButtonDown += (_, _) => list.SelectedItem = check;
            list.Items.Add(check);
        }
        Grid.SetRow(list, 1);
        root.Children.Add(list);

        var actions = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        Button AddAction(string text, Action action)
        {
            var button = new Button
            {
                Content = text,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(10, 4, 10, 4),
                MinWidth = 64
            };
            button.Click += (_, _) => action();
            actions.Children.Add(button);
            return button;
        }

        AddAction(L("InfoWin.MoveUp", "Move up"), () =>
        {
            var index = list.SelectedIndex;
            if (index <= 0) return;
            var item = list.Items[index];
            list.Items.RemoveAt(index);
            list.Items.Insert(index - 1, item);
            list.SelectedIndex = index - 1;
        });
        AddAction(L("InfoWin.MoveDown", "Move down"), () =>
        {
            var index = list.SelectedIndex;
            if (index < 0 || index >= list.Items.Count - 1) return;
            var item = list.Items[index];
            list.Items.RemoveAt(index);
            list.Items.Insert(index + 1, item);
            list.SelectedIndex = index + 1;
        });
        AddAction(L("InfoWin.SelectAll", "Select all"), () =>
        {
            foreach (CheckBox item in list.Items) item.IsChecked = true;
        });
        AddAction(L("InfoWin.RestoreDefaults", "Restore defaults"), () =>
        {
            foreach (CheckBox item in list.Items)
                item.IsChecked = item.Tag is string key && defaults.Contains(key);
            var items = list.Items.Cast<CheckBox>()
                .ToDictionary(item => (string)item.Tag!, StringComparer.Ordinal);
            list.Items.Clear();
            foreach (var key in InfoSvc.DefaultVisibleKeys(kind))
                if (items.TryGetValue(key, out var item))
                    list.Items.Add(item);
            foreach (var key in InfoSvc.PropertyKeys(kind))
                if (!defaults.Contains(key) && items.TryGetValue(key, out var remainingItem))
                    list.Items.Add(remainingItem);
        });
        AddAction(L("InfoWin.ClearAll", "Clear all"), () =>
        {
            foreach (CheckBox item in list.Items) item.IsChecked = false;
        });

        var save = new Button
        {
            Content = L("Common.Save", "Save"),
            Margin = new Thickness(0, 6, 6, 0),
            Padding = new Thickness(14, 5, 14, 5),
            MinWidth = 76
        };
        save.Click += (_, _) =>
        {
            var chosen = list.Items.Cast<CheckBox>()
                .Where(item => item.IsChecked == true && item.Tag is string)
                .Select(item => (string)item.Tag!)
                .ToList();
            InfoSvc.SaveVisibleKeys(kind, chosen);
            dialog.DialogResult = true;
        };
        actions.Children.Add(save);

        var cancel = new Button
        {
            Content = L("Common.Cancel", "Cancel"),
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(14, 5, 14, 5),
            MinWidth = 76
        };
        cancel.Click += (_, _) => dialog.Close();
        actions.Children.Add(cancel);

        Grid.SetRow(actions, 2);
        root.Children.Add(actions);
        dialog.Content = root;
        dialog.ShowDialog();
        if (dialog.DialogResult == true)
            RefreshSheet();
    }

    private void BuildUi()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header — right-click opens the property configuration dialog.
        var headerPanel = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        _kindLabel.FontSize = 11;
        _kindLabel.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        _titleLabel.FontSize = 16;
        _titleLabel.FontWeight = FontWeights.SemiBold;
        _titleLabel.TextWrapping = TextWrapping.Wrap;
        _subtitleLabel.FontSize = 12;
        _subtitleLabel.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryBrush");
        headerPanel.Children.Add(_kindLabel);
        headerPanel.Children.Add(_titleLabel);
        headerPanel.Children.Add(_subtitleLabel);
        _header.Child = headerPanel;
        _header.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        _header.MouseRightButtonUp += (_, e) =>
        {
            ShowPropertiesDialog();
            e.Handled = true;
        };
        Grid.SetRow(_header, 0);
        root.Children.Add(_header);

        var body = new StackPanel { Margin = new Thickness(14, 8, 14, 8) };
        body.Children.Add(_rows);
        _message.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryBrush");
        _message.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(_message);
        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        // Bottom action bar (owner rule: actions live at the bottom).
        var bar = new Grid { Margin = new Thickness(10, 8, 10, 10) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _chkFollow.IsChecked = true;
        _chkFollow.Margin = new Thickness(0, 0, 10, 0);
        _chkFollow.VerticalAlignment = VerticalAlignment.Center;
        _chkPin.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_chkFollow, 0);
        Grid.SetColumn(_chkPin, 1);
        bar.Children.Add(_chkFollow);
        bar.Children.Add(_chkPin);
        var column = 3;
        foreach (var button in new[] { _btnProperties, _btnRefresh, _btnClose })
        {
            button.Margin = new Thickness(6, 0, 0, 0);
            button.Padding = new Thickness(12, 4, 12, 4);
            Grid.SetColumn(button, column++);
            bar.Children.Add(button);
        }
        _btnProperties.Click += (_, _) => ShowPropertiesDialog();
        _btnRefresh.Click += (_, _) => RefreshSheet();
        _btnClose.Click += (_, _) => Close();
        var barBorder = new Border
        {
            Child = bar,
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        barBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        Grid.SetRow(barBorder, 2);
        root.Children.Add(barBorder);

        Content = root;
    }

    protected override void ApplyLocalizedText()
    {
        Title = L("InfoWin.Title", "Information");
        _header.ToolTip = L("InfoWin.PropertiesTip", "Right-click here to choose the properties shown for this kind of item.");
        _chkFollow.Content = L("InfoWin.Follow", "Follow selection");
        _chkPin.Content = L("InfoWin.Pin", "Pin");
        _btnProperties.Content = L("InfoWin.Properties", "Properties");
        _btnRefresh.Content = L("Common.Refresh", "Refresh");
        _btnClose.Content = L("Common.Close", "Close");
        if (_ref is null)
            ShowEmpty();
        else
            RefreshSheet();
    }

    private static string L(string key, string fallback)
    {
        try
        {
            return Loc.Get(key, fallback);
        }
        catch
        {
            return fallback;
        }
    }
}
