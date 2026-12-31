using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using ShouTech.App.Common;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// ShouTech's free-form label workspace. All stored coordinates and dimensions
/// are millimetres; the canvas scale is only a screen presentation factor.
/// </summary>
public sealed class LabelDesignSurface : UserControl
{
    private const double ScreenScale = 3.2;
    private readonly Canvas _canvas = new();
    private readonly StackPanel _properties = new();
    private readonly TextBox _x = FieldBox();
    private readonly TextBox _y = FieldBox();
    private readonly TextBox _width = FieldBox();
    private readonly TextBox _height = FieldBox();
    private readonly TextBox _content = FieldBox();
    private readonly TextBox _fontSize = FieldBox();
    private readonly ComboBox _font = new() { Width = 150 };
    private readonly ComboBox _color = new() { Width = 150 };
    private readonly ComboBox _alignment = new() { Width = 150 };
    private readonly CheckBox _bold = new();
    private readonly CheckBox _visible = new() { IsChecked = true };
    private readonly TextBox _fieldSearch = FieldBox();
    private readonly StackPanel _palette = new();
    private Point _paletteDragStart;
    private readonly TextBlock _selectionTitle = new() { FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _sizeInfo = new();
    private LabelDesign? _design;
    private IReadOnlyDictionary<string, string> _sampleValues = new Dictionary<string, string>();
    private LabelDesignElement? _selected;
    private readonly HashSet<LabelDesignElement> _selection = new();
    private readonly Dictionary<LabelDesignElement, (double X, double Y)> _dragOrigins = new();
    private readonly TextBox _findBox = FieldBox();
    private readonly TextBox _replaceBox = FieldBox();
    private readonly TextBlock _findStatus = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _showRulers = new() { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _showGuides = new() { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private Canvas? _topRuler;
    private Canvas? _leftRuler;
    private Border? _rulerCorner;
    private Point? _frameStart;
    private Rectangle? _frameRect;
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private bool _updatingProperties;
    private Point _dragStart;
    private double _dragX;
    private double _dragY;

    public event EventHandler? DesignChanged;

    private sealed record FieldChoice(string Key, string CaptionKey, string GroupKey, string Kind = "FIELD")
    {
        public string Caption => L(CaptionKey, Key);
        public override string ToString() => Caption;
    }

    // One general designer palette: every printable target supplies
    // its dataset as grouped field cubes. CLASS and ITEMS_GROUP are
    // distinct variables, never merged.
    private static string GroupFor(string key) => key switch
    {
        _ when key.StartsWith("COMPANY_", StringComparison.Ordinal) || key is "CURRENCY" or "BRANCH" => "BarcodeDesign.SectionCompany",
        _ when key.Contains("PRICE", StringComparison.Ordinal) || key == "TAX_RATE" => "BarcodeDesign.SectionPrices",
        _ => "BarcodeDesign.SectionItem"
    };

    private FieldChoice[] _fields = DefaultFields;
    private static readonly FieldChoice[] DefaultFields = LabelDesign.Variables
        .Select(v => new FieldChoice(v.Key, v.CaptionKey, GroupFor(v.Key)))
        .Concat(new[]
        {
            new FieldChoice("TEXT", "BarcodeDesign.Surface.AddText", "BarcodeDesign.SectionObjects", "TEXT"),
            new FieldChoice("BARCODE", "BarcodeDesign.Surface.AddBarcode", "BarcodeDesign.SectionObjects", "BARCODE"),
            new FieldChoice("IMAGE", "BarcodeDesign.Surface.AddImage", "BarcodeDesign.SectionObjects", "IMAGE"),
            new FieldChoice("LINE", "BarcodeDesign.Surface.AddLine", "BarcodeDesign.SectionObjects", "LINE"),
            new FieldChoice("RECTANGLE", "BarcodeDesign.Surface.AddBox", "BarcodeDesign.SectionObjects", "RECTANGLE")
        }).ToArray();

    private static string L(string key, string fallback)
    {
        var text = AppHost.Localization.GetString(key, fallback);
        return string.IsNullOrWhiteSpace(text) || text == key ? fallback : text;
    }

    public LabelDesignSurface()
    {
        Focusable = true;
        PreviewKeyDown += OnPreviewKeyDown;
        foreach (var combo in new[] { _font, _color, _alignment })
            combo.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        BuildWorkspace();
        BuildPalette();
    }

    public void SetDesign(LabelDesign design, IReadOnlyDictionary<string, string>? sampleValues = null)
    {
        _design = design;
        _sampleValues = sampleValues ?? new Dictionary<string, string>();
        _design.Elements ??= new List<LabelDesignElement>();
        _selection.Clear();
        _selected = null;
        Render();
    }

    public LabelDesign? CurrentDesign => _design;

    /// <summary>General designer entry: each printable target
    /// supplies its own grouped dataset; the same field cubes,
    /// drag/drop, canvas and properties serve barcode labels,
    /// invoices and other documents.</summary>
    public void SetFields(IEnumerable<(string Key, string CaptionKey, string GroupKey)> fields)
    {
        _fields = fields.Select(f => new FieldChoice(f.Key, f.CaptionKey, f.GroupKey))
            .Concat(DefaultFields.Where(f => f.Kind != "FIELD"))
            .ToArray();
        BuildPalette();
    }

    public static void EnsureStarterElements(LabelDesign design)
        => design.EnsureStarterElements();

    private void BuildWorkspace()
    {
        var root = new DockPanel { LastChildFill = true };
        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        toolbar.Children.Add(new TextBlock
        {
            Text = L("BarcodeDesign.Surface.PaletteHint",
                "Drag a field cube onto the design, or double-click it. At print time it becomes the real value."),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 4),
            TextWrapping = TextWrapping.Wrap
        });
        AddToolButton(toolbar, L("Common.Undo", "Undo"), Undo);
        AddToolButton(toolbar, L("Common.Redo", "Redo"), Redo);
        AddToolButton(toolbar, L("Common.Copy", "Copy"), CopySelected);
        AddToolButton(toolbar, L("Common.Paste", "Paste"), PasteElement);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.Duplicate", "Duplicate"), DuplicateSelected);
        AddToolButton(toolbar, L("Common.Delete", "Delete"), DeleteSelected);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.BringForward", "Bring forward"), BringForward);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.SendBackward", "Send backward"), SendBackward);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.SelectAll", "Select all"), SelectAll);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.Group", "Group"), GroupSelected);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.Ungroup", "Ungroup"), UngroupSelected);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.Repair", "Repair template"), RepairTemplate);
        _showRulers.Content = L("BarcodeDesign.Surface.Ruler", "Ruler");
        _showRulers.Margin = new Thickness(4, 0, 8, 4);
        _showRulers.Checked += (_, _) => ApplyRulerVisibility();
        _showRulers.Unchecked += (_, _) => ApplyRulerVisibility();
        toolbar.Children.Add(_showRulers);
        _showGuides.Content = L("BarcodeDesign.Surface.Guides", "Guides");
        _showGuides.Margin = new Thickness(0, 0, 8, 4);
        _showGuides.Checked += (_, _) => Render();
        _showGuides.Unchecked += (_, _) => Render();
        toolbar.Children.Add(_showGuides);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.ClearGuides", "Clear guides"), ClearGuides);
        _findBox.Width = 110;
        _findBox.ToolTip = L("BarcodeDesign.Surface.Find", "Find");
        toolbar.Children.Add(_findBox);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.FindNext", "Find next"), FindNext);
        _replaceBox.Width = 110;
        _replaceBox.ToolTip = L("BarcodeDesign.Surface.Replace", "Replace");
        toolbar.Children.Add(_replaceBox);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.Replace", "Replace"), ReplaceCurrent);
        AddToolButton(toolbar, L("BarcodeDesign.Surface.ReplaceAll", "Replace all"), ReplaceAll);
        toolbar.Children.Add(_findStatus);
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 190 });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });

        var paletteCard = new Border
        {
            Padding = new Thickness(8),
            BorderThickness = new Thickness(0, 0, 1, 0)
        };
        paletteCard.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        paletteCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var paletteDock = new DockPanel { LastChildFill = true };
        var paletteTitle = new TextBlock
        {
            Text = L("BarcodeDesign.Surface.Fields", "Fields"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        };
        DockPanel.SetDock(paletteTitle, Dock.Top);
        paletteDock.Children.Add(paletteTitle);
        _fieldSearch.Margin = new Thickness(0, 0, 0, 8);
        _fieldSearch.ToolTip = L("Common.Search", "Search");
        _fieldSearch.TextChanged += (_, _) => BuildPalette();
        DockPanel.SetDock(_fieldSearch, Dock.Top);
        paletteDock.Children.Add(_fieldSearch);
        paletteDock.Children.Add(new ScrollViewer
        {
            Content = _palette,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        paletteCard.Child = paletteDock;
        Grid.SetColumn(paletteCard, 0);
        split.Children.Add(paletteCard);

        var workArea = new DockPanel { LastChildFill = true };
        workArea.SetResourceReference(Panel.BackgroundProperty, "SurfaceSecondaryBrush");
        _sizeInfo.Margin = new Thickness(8, 3, 8, 5);
        _sizeInfo.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        DockPanel.SetDock(_sizeInfo, Dock.Bottom);
        workArea.Children.Add(_sizeInfo);

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(8)
        };
        var canvasHost = new Grid { VerticalAlignment = VerticalAlignment.Top };
        canvasHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
        canvasHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        canvasHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        canvasHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rulerCorner = BuildCorner();
        canvasHost.Children.Add(_rulerCorner);
        var topRuler = new Canvas { Height = 22 };
        _topRuler = topRuler;
        topRuler.MouseLeftButtonDown += (_, e) => AddGuide(horizontal: false, e.GetPosition(topRuler).X / ScreenScale);
        topRuler.SetResourceReference(Panel.BackgroundProperty, "SurfaceBrush");
        Grid.SetRow(topRuler, 0);
        Grid.SetColumn(topRuler, 1);
        canvasHost.Children.Add(topRuler);
        var leftRuler = new Canvas { Width = 22 };
        _leftRuler = leftRuler;
        leftRuler.MouseLeftButtonDown += (_, e) => AddGuide(horizontal: true, e.GetPosition(leftRuler).Y / ScreenScale);
        leftRuler.SetResourceReference(Panel.BackgroundProperty, "SurfaceBrush");
        Grid.SetRow(leftRuler, 1);
        Grid.SetColumn(leftRuler, 0);
        canvasHost.Children.Add(leftRuler);
        var paperBorder = new Border
        {
            Background = Brushes.White,
            BorderThickness = new Thickness(1),
            Child = _canvas,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.16 }
        };
        Grid.SetRow(paperBorder, 1);
        Grid.SetColumn(paperBorder, 1);
        canvasHost.Children.Add(paperBorder);
        _canvas.MouseLeftButtonDown += CanvasMouseDown;
        _canvas.MouseMove += CanvasMouseMove;
        _canvas.MouseLeftButtonUp += CanvasMouseUp;
        _canvas.AllowDrop = true;
        _canvas.DragOver += CanvasDragOver;
        _canvas.Drop += CanvasDrop;
        scroll.Content = canvasHost;
        workArea.Children.Add(scroll);
        Grid.SetColumn(workArea, 1);
        split.Children.Add(workArea);

        var propertyCard = new Border
        {
            Padding = new Thickness(8),
            BorderThickness = new Thickness(1, 0, 0, 0)
        };
        propertyCard.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        propertyCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        propertyCard.Child = BuildProperties();
        Grid.SetColumn(propertyCard, 2);
        split.Children.Add(propertyCard);
        root.Children.Add(split);
        Content = root;

        Loaded += (_, _) => DrawRulers(topRuler, leftRuler);
    }

    private static Border BuildCorner()
    {
        var corner = new Border { BorderThickness = new Thickness(0, 0, 1, 1) };
        corner.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        corner.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return corner;
    }

    private StackPanel BuildProperties()
    {
        var panel = new StackPanel();
        panel.Children.Add(_selectionTitle);
        panel.Children.Add(new Separator { Margin = new Thickness(0, 8, 0, 8) });
        AddProperty(panel, L("BarcodeDesign.Surface.Xmm", "X (mm)"), _x);
        AddProperty(panel, L("BarcodeDesign.Surface.Ymm", "Y (mm)"), _y);
        AddProperty(panel, L("BarcodeDesign.Surface.WidthMm", "Width (mm)"), _width);
        AddProperty(panel, L("BarcodeDesign.Surface.HeightMm", "Height (mm)"), _height);
        AddProperty(panel, L("BarcodeDesign.Surface.TextOrImage", "Text / image"), _content);
        AddProperty(panel, L("BarcodeDesign.Surface.Font", "Font"), _font);
        AddProperty(panel, L("BarcodeDesign.Surface.FontSizePt", "Font size (pt)"), _fontSize);
        AddProperty(panel, L("BarcodeDesign.Surface.Color", "Color"), _color);
        AddProperty(panel, L("BarcodeDesign.Surface.Alignment", "Alignment"), _alignment);
        _bold.Content = L("BarcodeDesign.Bold", "Bold");
        panel.Children.Add(_bold);
        _visible.Content = L("BarcodeDesign.Surface.Visible", "Visible");
        panel.Children.Add(_visible);
        AddToolButton(panel, L("BarcodeDesign.Surface.ApplyProperties", "Apply properties"), ApplyProperties);
        AddToolButton(panel, L("BarcodeDesign.Surface.CenterH", "Center horizontally"), CenterSelected);
        AddToolButton(panel, L("BarcodeDesign.Surface.CenterV", "Center vertically"), MiddleSelected);
        AddToolButton(panel, L("BarcodeDesign.Surface.AlignTopLeft", "Align to top-left"), TopLeftSelected);
        foreach (var f in new[] { "Segoe UI", "Arial", "Tahoma", "Consolas", "Times New Roman", "Cairo" })
            _font.Items.Add(f);
        _font.SelectedIndex = 0;
        _color.ItemsSource = new[] { "Black", "Dark Blue", "Dark Red", "Forest Green", "Dim Gray", "Brown", "White" };
        _color.SelectedIndex = 0;
        _alignment.ItemsSource = new[] { "Left", "Center", "Right" };
        _alignment.SelectedIndex = 1;
        return panel;
    }

    private static void AddProperty(Panel panel, string label, Control control)
    {
        var caption = new TextBlock { Text = label, Margin = new Thickness(0, 7, 0, 2), FontSize = 11 };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        panel.Children.Add(caption);
        control.Margin = new Thickness(0, 0, 0, 2);
        panel.Children.Add(control);
    }

    private static TextBox FieldBox()
    {
        // Central field style carries the height token
        // (24 px Arabic / 22 px otherwise) and button/field colors.
        var box = new TextBox();
        box.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        return box;
    }

    private static void AddToolButton(Panel panel, string caption, Action action)
    {
        var button = new Button
        {
            Content = caption,
            Margin = new Thickness(0, 0, 5, 4),
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        button.SetResourceReference(StyleProperty, "VisuButtonStyle");
        button.Click += (_, _) => action();
        panel.Children.Add(button);
    }


    private void BuildPalette()
    {
        _palette.Children.Clear();
        var query = _fieldSearch.Text.Trim();
        foreach (var group in _fields
                     .Where(f => query.Length == 0
                         || f.Caption.Contains(query, StringComparison.OrdinalIgnoreCase)
                         || f.Key.Contains(query, StringComparison.OrdinalIgnoreCase))
                     .GroupBy(f => f.GroupKey))
        {
            var caption = new TextBlock
            {
                Text = L(group.Key, group.Key),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 4)
            };
            caption.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            _palette.Children.Add(caption);
            foreach (var field in group)
                _palette.Children.Add(FieldCube(field));
        }
    }

    private Border FieldCube(FieldChoice field)
    {
        var symbol = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        symbol.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = field.Caption,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var key = new TextBlock { Text = field.Key, FontSize = 9 };
        key.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        text.Children.Add(key);
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(symbol, Dock.Left);
        row.Children.Add(symbol);
        row.Children.Add(text);
        var cube = new Border
        {
            Child = row,
            Tag = field,
            Padding = new Thickness(7, 5, 7, 5),
            Margin = new Thickness(0, 0, 0, 5),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Cursor = Cursors.Hand,
            ToolTip = L("BarcodeDesign.Surface.PaletteHint",
                "Drag a field cube onto the design, or double-click it. At print time it becomes the real value.")
        };
        cube.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        cube.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        cube.MouseLeftButtonDown += (_, e) =>
        {
            _paletteDragStart = e.GetPosition(cube);
            if (e.ClickCount == 2)
                AddField(field, null);
        };
        cube.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var point = e.GetPosition(cube);
            if (Math.Abs(point.X - _paletteDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(point.Y - _paletteDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            DragDrop.DoDragDrop(cube,
                new DataObject("ShouTech.DesignField", field),
                DragDropEffects.Copy);
        };
        return cube;
    }

    private static void CanvasDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("ShouTech.DesignField")
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void CanvasDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("ShouTech.DesignField") is not FieldChoice field)
            return;
        var point = e.GetPosition(_canvas);
        AddField(field, new Point(point.X / ScreenScale, point.Y / ScreenScale));
        e.Handled = true;
    }

    private void AddField(FieldChoice field, Point? atMm)
    {
        if (_design is null) return;
        if (field.Kind == "IMAGE")
        {
            AddImage();
            return;
        }
        var width = field.Kind == "BARCODE"
            ? Math.Max(12, _design.WidthMm - 4)
            : Math.Min(Math.Max(18, _design.WidthMm - 4), 45);
        var height = field.Kind switch
        {
            "BARCODE" => Math.Min(18, Math.Max(10, _design.HeightMm * 0.35)),
            "LINE" => 1,
            "RECTANGLE" => 10,
            _ => 6
        };
        var x = atMm?.X ?? Math.Max(0, (_design.WidthMm - width) / 2);
        var y = atMm?.Y ?? Math.Max(0, (_design.HeightMm - height) / 2);
        AddElement(new LabelDesignElement
        {
            Kind = field.Kind,
            FieldKey = field.Kind is "FIELD" or "BARCODE" ? field.Key : string.Empty,
            Text = field.Kind == "TEXT"
                ? L("BarcodeDesign.Surface.TextSample", "Text")
                : field.Key,
            Xmm = x,
            Ymm = y,
            WidthMm = width,
            HeightMm = height,
            FontSize = field.Key is "COMPANY_NAME" or "ITEM_NAME" ? 11 : 9,
            Bold = field.Key is "COMPANY_NAME" or "ITEM_NAME" or "SALE_PRICE"
        });
    }

    private void DrawRulers(Canvas top, Canvas left)
    {
        if (_design is null) return;
        var w = _design.WidthMm * ScreenScale;
        var h = _design.HeightMm * ScreenScale;
        top.Width = w;
        left.Height = h;
        top.Children.Clear();
        left.Children.Clear();
        for (var mm = 0; mm <= _design.WidthMm; mm += 5)
        {
            var x = mm * ScreenScale;
            top.Children.Add(new Line { X1 = x, X2 = x, Y1 = 12, Y2 = mm % 10 == 0 ? 21 : 17, Stroke = Brushes.Gray, StrokeThickness = 0.7 });
            if (mm % 10 == 0)
                top.Children.Add(new TextBlock { Text = mm.ToString(CultureInfo.InvariantCulture), FontSize = 8, Foreground = Brushes.DimGray, Margin = new Thickness(x + 2, 0, 0, 0) });
        }
        for (var mm = 0; mm <= _design.HeightMm; mm += 5)
        {
            var y = mm * ScreenScale;
            left.Children.Add(new Line { X1 = 12, X2 = mm % 10 == 0 ? 21 : 17, Y1 = y, Y2 = y, Stroke = Brushes.Gray, StrokeThickness = 0.7 });
            if (mm % 10 == 0)
                left.Children.Add(new TextBlock { Text = mm.ToString(CultureInfo.InvariantCulture), FontSize = 8, Foreground = Brushes.DimGray, Margin = new Thickness(0, y + 1, 0, 0) });
        }
    }

    private void Render()
    {
        if (_design is null) return;
        _canvas.Width = _design.WidthMm * ScreenScale;
        _canvas.Height = _design.HeightMm * ScreenScale;
        _canvas.Background = new SolidColorBrush(Color.FromRgb(255, 255, 255));
        _canvas.Children.Clear();
        for (var mm = 5; mm < _design.WidthMm; mm += 5)
            _canvas.Children.Add(new Line { X1 = mm * ScreenScale, X2 = mm * ScreenScale, Y1 = 0, Y2 = _canvas.Height, Stroke = new SolidColorBrush(Color.FromArgb(35, 120, 135, 150)), StrokeThickness = 0.35 });
        for (var mm = 5; mm < _design.HeightMm; mm += 5)
            _canvas.Children.Add(new Line { X1 = 0, X2 = _canvas.Width, Y1 = mm * ScreenScale, Y2 = mm * ScreenScale, Stroke = new SolidColorBrush(Color.FromArgb(35, 120, 135, 150)), StrokeThickness = 0.35 });
        _sizeInfo.Text = L("BarcodeDesign.Surface.SizeInfo",
                "Label: {0:0.##} x {1:0.##} mm | Coordinates and object sizes are stored in millimetres")
            .Replace("{0:0.##}", _design.WidthMm.ToString("0.##", CultureInfo.InvariantCulture))
            .Replace("{1:0.##}", _design.HeightMm.ToString("0.##", CultureInfo.InvariantCulture));
        if (_showGuides.IsChecked == true)
        {
            foreach (var gx in _design.GuidesXmm)
                _canvas.Children.Add(new Line { X1 = gx * ScreenScale, X2 = gx * ScreenScale, Y1 = 0, Y2 = _canvas.Height, Stroke = Brushes.DodgerBlue, StrokeThickness = 0.8, StrokeDashArray = new DoubleCollection { 4, 3 } });
            foreach (var gy in _design.GuidesYmm)
                _canvas.Children.Add(new Line { X1 = 0, X2 = _canvas.Width, Y1 = gy * ScreenScale, Y2 = gy * ScreenScale, Stroke = Brushes.DodgerBlue, StrokeThickness = 0.8, StrokeDashArray = new DoubleCollection { 4, 3 } });
        }
        foreach (var element in _design.Elements.Where(e => e.Visible))
        {
            element.Normalize();
            var visual = CreateElementVisual(element, screen: true);
            visual.Width = element.WidthMm * ScreenScale;
            visual.Height = element.HeightMm * ScreenScale;
            visual.Tag = element;
            visual.Cursor = Cursors.SizeAll;
            visual.BorderThickness = new Thickness(_selection.Contains(element) ? 1.5 : 0.5);
            visual.BorderBrush = _selection.Contains(element) ? AccentBrush() : new SolidColorBrush(Color.FromArgb(80, 70, 80, 90));
            visual.MouseLeftButtonDown += ElementMouseDown;
            visual.MouseMove += ElementMouseMove;
            visual.MouseLeftButtonUp += ElementMouseUp;
            Canvas.SetLeft(visual, element.Xmm * ScreenScale);
            Canvas.SetTop(visual, element.Ymm * ScreenScale);
            _canvas.Children.Add(visual);
            if (ReferenceEquals(element, _selected) && _selection.Count == 1)
                AddResizeGrip(visual, element);
        }
        DrawRulersFromRender();
        LoadProperties();
    }

    private void DrawRulersFromRender()
    {
        if (Content is not DockPanel root || root.Children.OfType<Grid>().FirstOrDefault() is not Grid split) return;
        var work = split.Children.OfType<DockPanel>().FirstOrDefault();
        var scroll = work?.Children.OfType<ScrollViewer>().FirstOrDefault();
        if (scroll?.Content is not Grid host || host.Children.Count < 3) return;
        if (host.Children[1] is Canvas top && host.Children[2] is Canvas left)
            DrawRulers(top, left);
    }

    private Border CreateElementVisual(LabelDesignElement element, bool screen)
    {
        var border = new Border { Background = Brushes.Transparent, ClipToBounds = true };
        var color = BarcodeLabelPrinter.ResolveBrush(element.Color, Brushes.Black);
        FrameworkElement child;
        var kind = element.Kind.ToUpperInvariant();
        if (kind == "BARCODE")
        {
            var code = PreviewValue(element.FieldKey);
            try
            {
                child = new Viewbox
                {
                    Stretch = Stretch.Uniform,
                    Child = BarcodeLabelPrinter.BuildBarcode(
                        _design?.Symbology ?? LabelDesign.SymbologyCode128,
                        string.IsNullOrWhiteSpace(code)
                            ? (element.FieldKey == "GS1_LINK" ? code : "6281001234562")
                            : code,
                        PageSetup.MmToDip(_design?.ModuleWidth ?? 0.53),
                        PageSetup.MmToDip(_design?.BarHeight ?? 11.64),
                        PageSetup.MmToDip(_design?.QuietZoneMm ?? 2), color, Brushes.Transparent)
                };
            }
            catch (ArgumentException)
            {
                child = new TextBlock { Text = L("BarcodeDesign.InvalidBarcodeData", "Invalid barcode data"), Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
            }
        }
        else if (kind == "RECTANGLE")
        {
            child = new Border { BorderBrush = color, BorderThickness = new Thickness(1), Background = Brushes.Transparent };
        }
        else if (kind == "LINE")
        {
            child = new Rectangle { Fill = color, Height = Math.Max(1, element.HeightMm * (screen ? ScreenScale : 1)), VerticalAlignment = VerticalAlignment.Center };
        }
        else if (kind == "IMAGE")
        {
            child = BuildImage(element.Text);
        }
        else
        {
            var text = kind == "TEXT" ? element.Text : PreviewValue(element.FieldKey);
            var block = new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily(element.Font),
                FontSize = screen ? element.FontSize * 1.25 : element.FontSize * 96 / 72,
                FontWeight = element.Bold ? FontWeights.Bold : FontWeights.Normal,
                Foreground = color,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = element.Alignment switch
                {
                    "Left" => TextAlignment.Left,
                    "Right" => TextAlignment.Right,
                    _ => TextAlignment.Center
                },
                VerticalAlignment = VerticalAlignment.Center
            };
            child = block;
        }
        border.Child = child;
        return border;
    }

    private static FrameworkElement BuildImage(string source)
    {
        try
        {
            if (source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var comma = source.IndexOf(',');
                var bytes = Convert.FromBase64String(source[(comma + 1)..]);
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return new Image { Source = bitmap, Stretch = Stretch.Uniform };
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ex is AppError appError ? appError.Code : ErrorCodes.WindowOperationFailed, ex, nameof(LabelDesignSurface));
        }
        return new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = new TextBlock { Text = L("BarcodeDesign.Surface.Image", "Image"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
    }

    private string PreviewValue(string key)
    {
        if (_sampleValues.TryGetValue(key, out var sample)) return sample;
        return key switch
    {
        "ITEM_NAME" => "Sample Product",
        "ITEM_CODE" => "MAT-0001",
        "BARCODE" => "6281001234562",
        "GS1_LINK" => Gs1Link.TryBuild("6281001234562") ?? string.Empty,
        "SALE_PRICE" => "25.000",
        "WHOLESALE_PRICE" => "21.000",
        "DESCRIPTION" => "Item description",
        "UNIT" => "Piece",
        "CLASS" => "General",
        "BRAND" => "Brand",
        "EXPIRY_DATE" => AppClock.Today.AddYears(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        "PRODUCTION_DATE" => AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        "ITEMS_GROUP" => "Promotion group",
        // Live company identity, never a hardcoded name/currency:
        // the designer preview must follow the open company.
        "COMPANY_NAME" => AppState.CurrentCompanyDisplayName,
        "COMPANY_ADDRESS" => "Company address",
        "COMPANY_PHONE" => "0000 0000",
        "CURRENCY" => CoCcy.Code(),
        "TAX_RATE" => "0%",
        "BRANCH" => "Main branch",
        "PRINT_DATE" => AppClock.LocalNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => key
        };
    }

    private static SolidColorBrush AccentBrush()
        => System.Windows.Application.Current?.TryFindResource("AccentBrush") as SolidColorBrush
           ?? Brushes.DodgerBlue;

    private void ElementMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border || border.Tag is not LabelDesignElement element) return;
        Focus();
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (shift)
        {
            // Shift+click toggles one object in the selection
            // (FastReport/AccuZIP multi-select semantics).
            if (!_selection.Remove(element)) _selection.Add(element);
            _selected = _selection.Contains(element) ? element : _selection.FirstOrDefault();
        }
        else if (!_selection.Contains(element))
        {
            // Clicking a grouped object selects its whole group.
            _selection.Clear();
            foreach (var member in GroupMembers(element)) _selection.Add(member);
            _selected = element;
        }
        else
        {
            _selected = element;
        }
        _dragStart = e.GetPosition(_canvas);
        _dragX = element.Xmm;
        _dragY = element.Ymm;
        _dragOrigins.Clear();
        foreach (var member in _selection) _dragOrigins[member] = (member.Xmm, member.Ymm);
        border.CaptureMouse();
        Render();
        e.Handled = true;
    }

    private LabelDesignElement[] GroupMembers(LabelDesignElement element)
        => element.GroupId.Length == 0 || _design is null
            ? new[] { element }
            : _design.Elements.Where(e => e.GroupId == element.GroupId).ToArray();

    private void SetSelection(IEnumerable<LabelDesignElement> elements, LabelDesignElement? primary = null)
    {
        _selection.Clear();
        foreach (var element in elements) _selection.Add(element);
        _selected = primary ?? _selection.FirstOrDefault();
        Render();
    }

    private void SelectAll()
    {
        if (_design is null) return;
        SetSelection(_design.Elements.Where(e => e.Visible));
    }

    private void GroupSelected()
    {
        if (_design is null || _selection.Count < 2) return;
        PushUndo();
        _design.GroupElements(_selection.Select(e => e.Id));
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UngroupSelected()
    {
        if (_design is null || _selection.Count == 0) return;
        PushUndo();
        _design.UngroupElements(_selection.Select(e => e.Id));
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RepairTemplate()
    {
        if (_design is null) return;
        PushUndo();
        var fixes = _design.Repair();
        _selection.RemoveWhere(e => !_design.Elements.Contains(e));
        if (_selected is not null && !_design.Elements.Contains(_selected))
            _selected = _selection.FirstOrDefault();
        _findStatus.Text = L("BarcodeDesign.Surface.Repaired", "Template repair: {0} fix(es)")
            .Replace("{0}", fixes.Count.ToString(CultureInfo.InvariantCulture));
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyRulerVisibility()
    {
        var visible = _showRulers.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (_topRuler is not null) _topRuler.Visibility = visible;
        if (_leftRuler is not null) _leftRuler.Visibility = visible;
        if (_rulerCorner is not null) _rulerCorner.Visibility = visible;
    }

    private void AddGuide(bool horizontal, double mm)
    {
        if (_design is null) return;
        PushUndo();
        var guides = horizontal ? _design.GuidesYmm : _design.GuidesXmm;
        guides.Add(Math.Round(mm, 2));
        _design.Normalized();
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearGuides()
    {
        if (_design is null || (_design.GuidesXmm.Count == 0 && _design.GuidesYmm.Count == 0)) return;
        PushUndo();
        _design.GuidesXmm.Clear();
        _design.GuidesYmm.Clear();
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool MatchesFind(LabelDesignElement element, string find)
        => element.Text.Contains(find, StringComparison.OrdinalIgnoreCase)
           || element.FieldKey.Contains(find, StringComparison.OrdinalIgnoreCase);

    private void FindNext()
    {
        if (_design is null || _findBox.Text.Length == 0) return;
        var matches = _design.Elements.Where(e => MatchesFind(e, _findBox.Text)).ToList();
        if (matches.Count == 0)
        {
            _findStatus.Text = L("BarcodeDesign.Surface.NotFound", "Not found in this design");
            return;
        }
        var current = _selected is null ? -1 : matches.IndexOf(_selected);
        var next = matches[(current + 1) % matches.Count];
        _findStatus.Text = string.Empty;
        SetSelection(GroupMembers(next), next);
        Focus();
    }

    private void ReplaceCurrent()
    {
        if (_design is null || _findBox.Text.Length == 0) return;
        if (_selected is null || !MatchesFind(_selected, _findBox.Text))
        {
            FindNext();
            return;
        }
        PushUndo();
        var single = new LabelDesign { Elements = new List<LabelDesignElement> { _selected } };
        single.ReplaceInElements(_findBox.Text, _replaceBox.Text);
        _findStatus.Text = L("BarcodeDesign.Surface.Replaced", "Replaced in {0} object(s)").Replace("{0}", "1");
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ReplaceAll()
    {
        if (_design is null || _findBox.Text.Length == 0) return;
        PushUndo();
        var changed = _design.ReplaceInElements(_findBox.Text, _replaceBox.Text);
        _findStatus.Text = changed == 0
            ? L("BarcodeDesign.Surface.NotFound", "Not found in this design")
            : L("BarcodeDesign.Surface.Replaced", "Replaced in {0} object(s)")
                .Replace("{0}", changed.ToString(CultureInfo.InvariantCulture));
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    // Empty-canvas drag frames a selection (Ctrl+drag in
    // FastReport; plain drag here, elements handle their own).
    private void CanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_design is null || e.OriginalSource is not (Canvas or Line)) return;
        Focus();
        _frameStart = e.GetPosition(_canvas);
        _canvas.CaptureMouse();
    }

    private void CanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (_frameStart is null || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(_canvas);
        _frameRect ??= new Rectangle
        {
            Stroke = AccentBrush(), StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = new SolidColorBrush(Color.FromArgb(30, 30, 144, 255))
        };
        if (!_canvas.Children.Contains(_frameRect)) _canvas.Children.Add(_frameRect);
        Canvas.SetLeft(_frameRect, Math.Min(_frameStart.Value.X, point.X));
        Canvas.SetTop(_frameRect, Math.Min(_frameStart.Value.Y, point.Y));
        _frameRect.Width = Math.Abs(point.X - _frameStart.Value.X);
        _frameRect.Height = Math.Abs(point.Y - _frameStart.Value.Y);
    }

    private void CanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_frameStart is null || _design is null) return;
        var start = _frameStart.Value;
        var point = e.GetPosition(_canvas);
        _frameStart = null;
        if (_canvas.IsMouseCaptured) _canvas.ReleaseMouseCapture();
        var x1 = Math.Min(start.X, point.X) / ScreenScale;
        var x2 = Math.Max(start.X, point.X) / ScreenScale;
        var y1 = Math.Min(start.Y, point.Y) / ScreenScale;
        var y2 = Math.Max(start.Y, point.Y) / ScreenScale;
        if (x2 - x1 < 0.5 && y2 - y1 < 0.5)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
                SetSelection(Array.Empty<LabelDesignElement>());
            else
                Render();
            return;
        }
        var framed = _design.Elements.Where(el => el.Visible
            && el.Xmm < x2 && el.Xmm + el.WidthMm > x1
            && el.Ymm < y2 && el.Ymm + el.HeightMm > y1).ToList();
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            framed = _selection.Concat(framed).Distinct().ToList();
        SetSelection(framed);
    }

    private void ElementMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || sender is not Border border || border.Tag is not LabelDesignElement element) return;
        if (_design is null || _dragOrigins.Count == 0) return;
        var point = e.GetPosition(_canvas);
        var dx = (point.X - _dragStart.X) / ScreenScale;
        var dy = (point.Y - _dragStart.Y) / ScreenScale;
        // Snap the dragged object's origin to a nearby guide.
        if (_showGuides.IsChecked == true)
        {
            foreach (var gx in _design.GuidesXmm)
                if (Math.Abs(_dragX + dx - gx) <= 1) dx = gx - _dragX;
            foreach (var gy in _design.GuidesYmm)
                if (Math.Abs(_dragY + dy - gy) <= 1) dy = gy - _dragY;
        }
        // Clamp the whole selection inside the label as one body.
        dx = Math.Clamp(dx,
            -_dragOrigins.Min(o => o.Value.X),
            _design.WidthMm - _dragOrigins.Max(o => o.Value.X + o.Key.WidthMm));
        dy = Math.Clamp(dy,
            -_dragOrigins.Min(o => o.Value.Y),
            _design.HeightMm - _dragOrigins.Max(o => o.Value.Y + o.Key.HeightMm));
        foreach (var (member, origin) in _dragOrigins)
        {
            member.Xmm = origin.X + dx;
            member.Ymm = origin.Y + dy;
        }
        // Move live visuals in place: re-rendering would drop the
        // mouse capture mid-drag.
        foreach (var visual in _canvas.Children.OfType<Border>()
                     .Where(v => v.Tag is LabelDesignElement))
        {
            var member = (LabelDesignElement)visual.Tag;
            Canvas.SetLeft(visual, member.Xmm * ScreenScale);
            Canvas.SetTop(visual, member.Ymm * ScreenScale);
        }
        LoadProperties();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ElementMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border border && border.IsMouseCaptured)
            border.ReleaseMouseCapture();
        Render();
    }

    private void AddResizeGrip(Border border, LabelDesignElement element)
    {
        var grip = new Thumb
        {
            Width = 10,
            Height = 10,
            Cursor = Cursors.SizeNWSE,
            Background = AccentBrush(),
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1)
        };
        grip.DragDelta += (_, e) =>
        {
            element.WidthMm = Math.Clamp(element.WidthMm + e.HorizontalChange / ScreenScale, 1, Math.Max(1, (_design?.WidthMm ?? 200) - element.Xmm));
            element.HeightMm = Math.Clamp(element.HeightMm + e.VerticalChange / ScreenScale, 1, Math.Max(1, (_design?.HeightMm ?? 300) - element.Ymm));
            border.Width = element.WidthMm * ScreenScale;
            border.Height = element.HeightMm * ScreenScale;
            LoadProperties();
        };
        var content = border.Child;
        border.Child = null;
        var overlay = new Grid();
        if (content is not null) overlay.Children.Add(content);
        overlay.Children.Add(new Border { Width = 10, Height = 10, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right, // FlowAlign: physical bottom-right resize anchor on the label canvas
            VerticalAlignment = VerticalAlignment.Bottom, Child = grip });
        border.Child = overlay;
        grip.DragCompleted += (_, _) =>
        {
            Render();
            DesignChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    private void Select(LabelDesignElement element)
        => SetSelection(GroupMembers(element), element);

    private void LoadProperties()
    {
        _updatingProperties = true;
        try
        {
            var has = _selected is not null;
            foreach (var control in new Control[] { _x, _y, _width, _height, _content, _font, _fontSize, _color, _alignment, _bold, _visible })
                control.IsEnabled = has;
            _selectionTitle.Text = _selected is null
                ? L("BarcodeDesign.Surface.NoSelection", "No object selected")
                : _selection.Count > 1
                    ? L("BarcodeDesign.Surface.SelectedCount", "{0} objects selected")
                        .Replace("{0}", _selection.Count.ToString(CultureInfo.InvariantCulture))
                    : $"{_selected.Kind} · {_selected.FieldKey}";
            if (_selected is null) return;
            _x.Text = F(_selected.Xmm);
            _y.Text = F(_selected.Ymm);
            _width.Text = F(_selected.WidthMm);
            _height.Text = F(_selected.HeightMm);
            _content.Text = _selected.Kind == "TEXT" || _selected.Kind == "IMAGE" ? _selected.Text : _selected.FieldKey;
            _font.SelectedItem = _selected.Font;
            _fontSize.Text = F(_selected.FontSize);
            _color.SelectedItem = _selected.Color;
            _alignment.SelectedItem = _selected.Alignment;
            _bold.IsChecked = _selected.Bold;
            _visible.IsChecked = _selected.Visible;
        }
        finally { _updatingProperties = false; }
    }

    private void ApplyProperties()
    {
        if (_selected is null || _updatingProperties) return;
        _selected.Xmm = ClampInput(_x.Text, _selected.Xmm, 0, _design?.WidthMm ?? 200);
        _selected.Ymm = ClampInput(_y.Text, _selected.Ymm, 0, _design?.HeightMm ?? 300);
        _selected.WidthMm = ClampInput(_width.Text, _selected.WidthMm, 1, _design?.WidthMm ?? 200);
        _selected.HeightMm = ClampInput(_height.Text, _selected.HeightMm, 1, _design?.HeightMm ?? 300);
        if (_selected.Kind is "TEXT" or "IMAGE") _selected.Text = _content.Text;
        else if (_selected.Kind == "FIELD") _selected.FieldKey = _content.Text.Trim().ToUpperInvariant();
        _selected.Font = _font.SelectedItem as string ?? "Segoe UI";
        _selected.FontSize = ClampInput(_fontSize.Text, _selected.FontSize, 5, 72);
        _selected.Color = _color.SelectedItem as string ?? "Black";
        _selected.Alignment = _alignment.SelectedItem as string ?? "Center";
        _selected.Bold = _bold.IsChecked == true;
        _selected.Visible = _visible.IsChecked == true;
        _selected.Normalize();
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_design is null)
            return;
        if (e.Key == Key.F3)
        {
            FindNext();
            e.Handled = true;
            return;
        }
        // Toolbar controls keep their own keys: arrows choose in
        // a combo/date, they do not nudge the design element.
        if (Keyboard.FocusedElement is TextBox or ComboBox
            or DatePicker or Button or CheckBox)
            return;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            switch (e.Key)
            {
                case Key.Z: Undo(); break;
                case Key.Y: Redo(); break;
                case Key.C: CopySelected(); break;
                case Key.X: CutSelected(); break;
                case Key.V: PasteElement(); break;
                case Key.D: DuplicateSelected(); break;
                case Key.A: SelectAll(); break;
                case Key.G when (Keyboard.Modifiers & ModifierKeys.Shift) != 0: UngroupSelected(); break;
                case Key.G: GroupSelected(); break;
                case Key.F: _findBox.Focus(); _findBox.SelectAll(); break;
                case Key.R: _replaceBox.Focus(); _replaceBox.SelectAll(); break;
                case Key.H: _replaceBox.Focus(); _replaceBox.SelectAll(); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        if (_selected is null) return;
        var step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 0.1 : 0.5;
        var (dx, dy) = e.Key switch
        {
            Key.Left => (-step, 0d),
            Key.Right => (step, 0d),
            Key.Up => (0d, -step),
            Key.Down => (0d, step),
            _ => (0d, 0d)
        };
        if (e.Key == Key.Delete) DeleteSelected();
        else if (dx == 0 && dy == 0) return;
        else
        {
            dx = Math.Clamp(dx, -_selection.Min(m => m.Xmm),
                _design.WidthMm - _selection.Max(m => m.Xmm + m.WidthMm));
            dy = Math.Clamp(dy, -_selection.Min(m => m.Ymm),
                _design.HeightMm - _selection.Max(m => m.Ymm + m.HeightMm));
            foreach (var member in _selection)
            {
                member.Xmm += dx;
                member.Ymm += dy;
            }
        }
        e.Handled = true;
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AddImage()
    {
        var dialog = new OpenFileDialog { Filter = L("BarcodeDesign.Surface.ImageFilter", "Image files") + "|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dialog.FileName);
            var ext = System.IO.Path.GetExtension(dialog.FileName).ToLowerInvariant();
            var mime = ext is ".jpg" or ".jpeg" ? "image/jpeg" : ext == ".gif" ? "image/gif" : ext == ".bmp" ? "image/bmp" : "image/png";
            AddElement(new LabelDesignElement { Kind = "IMAGE", Text = $"data:{mime};base64,{Convert.ToBase64String(bytes)}", Xmm = 2, Ymm = 2, WidthMm = 20, HeightMm = 12 });
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ex is AppError appError ? appError.Code : ErrorCodes.WindowOperationFailed, ex, nameof(LabelDesignSurface));
            DlgSvc.Error(null, ex.Message, L("BarcodeDesign.Surface.Image", "Image"));
        }
    }

    private void AddElement(LabelDesignElement element)
    {
        if (_design is null) return;
        PushUndo();
        element.Xmm = Math.Clamp(element.Xmm, 0, Math.Max(0, _design.WidthMm - element.WidthMm));
        element.Ymm = Math.Clamp(element.Ymm, 0, Math.Max(0, _design.HeightMm - element.HeightMm));
        _design.Elements.Add(element);
        _selection.Clear();
        _selection.Add(element);
        _selected = element;
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private string Snapshot() => JsonSerializer.Serialize(_design?.Elements ?? new List<LabelDesignElement>());

    private void PushUndo()
    {
        _undo.Push(Snapshot());
        _redo.Clear();
    }

    private void Restore(string snapshot)
    {
        if (_design is null) return;
        _design.Elements = JsonSerializer.Deserialize<List<LabelDesignElement>>(snapshot)
            ?? new List<LabelDesignElement>();
        _selection.Clear();
        _selected = _design.Elements.FirstOrDefault();
        if (_selected is not null) _selection.Add(_selected);
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(Snapshot());
        Restore(_undo.Pop());
    }

    private void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(Snapshot());
        Restore(_redo.Pop());
    }

    private void CopySelected()
    {
        if (_selection.Count > 0)
            Clipboard.SetText("ShouTech.DesignElements:" + JsonSerializer.Serialize(_selection.ToList()));
    }

    private void CutSelected()
    {
        CopySelected();
        DeleteSelected();
    }

    private void PasteElement()
    {
        if (_design is null || !Clipboard.ContainsText()) return;
        var text = Clipboard.GetText();
        try
        {
            List<LabelDesignElement>? elements = null;
            if (text.StartsWith("ShouTech.DesignElements:", StringComparison.Ordinal))
                elements = JsonSerializer.Deserialize<List<LabelDesignElement>>(
                    text["ShouTech.DesignElements:".Length..]);
            else if (text.StartsWith("ShouTech.DesignElement:", StringComparison.Ordinal))
            {
                var single = JsonSerializer.Deserialize<LabelDesignElement>(
                    text["ShouTech.DesignElement:".Length..]);
                if (single is not null) elements = new List<LabelDesignElement> { single };
            }
            if (elements is null || elements.Count == 0) return;
            PushUndo();
            var groupMap = new Dictionary<string, string>();
            foreach (var element in elements)
            {
                element.Id = Guid.NewGuid().ToString("N");
                if (element.GroupId.Length > 0)
                {
                    if (!groupMap.TryGetValue(element.GroupId, out var mapped))
                        groupMap[element.GroupId] = mapped = Guid.NewGuid().ToString("N");
                    element.GroupId = mapped;
                }
                element.Xmm = Math.Clamp(element.Xmm + 2, 0, Math.Max(0, _design.WidthMm - element.WidthMm));
                element.Ymm = Math.Clamp(element.Ymm + 2, 0, Math.Max(0, _design.HeightMm - element.HeightMm));
                _design.Elements.Add(element);
            }
            SetSelection(elements);
            DesignChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, nameof(PasteElement));
        }
    }

    private void DuplicateSelected()
    {
        if (_selection.Count == 0 || _design is null) return;
        PushUndo();
        var groupMap = new Dictionary<string, string>();
        var copies = new List<LabelDesignElement>();
        foreach (var source in _selection)
        {
            var groupId = string.Empty;
            if (source.GroupId.Length > 0)
            {
                if (!groupMap.TryGetValue(source.GroupId, out var mapped))
                    groupMap[source.GroupId] = mapped = Guid.NewGuid().ToString("N");
                groupId = mapped;
            }
            var copy = new LabelDesignElement
            {
                Kind = source.Kind, FieldKey = source.FieldKey, Text = source.Text,
                Xmm = Math.Clamp(source.Xmm + 2, 0, Math.Max(0, _design.WidthMm - source.WidthMm)),
                Ymm = Math.Clamp(source.Ymm + 2, 0, Math.Max(0, _design.HeightMm - source.HeightMm)),
                WidthMm = source.WidthMm, HeightMm = source.HeightMm,
                Font = source.Font, FontSize = source.FontSize, Bold = source.Bold,
                Color = source.Color, Alignment = source.Alignment, Visible = source.Visible,
                GroupId = groupId
            };
            _design.Elements.Add(copy);
            copies.Add(copy);
        }
        SetSelection(copies);
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DeleteSelected()
    {
        if (_selection.Count == 0 || _design is null) return;
        PushUndo();
        foreach (var member in _selection) _design.Elements.Remove(member);
        _selection.Clear();
        _selected = null;
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void BringForward() => MoveLayer(1);
    private void SendBackward() => MoveLayer(-1);

    private void MoveLayer(int direction)
    {
        if (_selected is null || _design is null) return;
        var index = _design.Elements.IndexOf(_selected);
        var next = Math.Clamp(index + direction, 0, _design.Elements.Count - 1);
        if (index == next) return;
        PushUndo();
        _design.Elements.RemoveAt(index);
        _design.Elements.Insert(next, _selected);
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CenterSelected()
    {
        if (_selected is null || _design is null) return;
        _selected.Xmm = Math.Max(0, (_design.WidthMm - _selected.WidthMm) / 2);
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void MiddleSelected()
    {
        if (_selected is null || _design is null) return;
        _selected.Ymm = Math.Max(0, (_design.HeightMm - _selected.HeightMm) / 2);
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TopLeftSelected()
    {
        if (_selected is null) return;
        _selected.Xmm = 0;
        _selected.Ymm = 0;
        Render();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    private static double ClampInput(string value, double fallback, double min, double max)
        => double.TryParse(LangDirSv.WesternDigits(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && double.IsFinite(result)
            ? Math.Clamp(result, min, max) : fallback;

    private static string F(double value) => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}