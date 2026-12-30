#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ShouTech.App.Common;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Reporting;

/// <summary>
/// Shared renderer for designer preview, one-off label printing and
/// bulk label printing. Physical geometry is always expressed in mm.
/// </summary>
public static class LabelDesignRenderer
{
    public static FrameworkElement BuildVisual(
        LabelDesign design,
        IReadOnlyDictionary<string, string>? values = null)
    {
        design.Normalized();
        var canvas = new Canvas
        {
            Width = PageSetup.MmToDip(design.WidthMm),
            Height = PageSetup.MmToDip(design.HeightMm),
            Background = BarcodeLabelPrinter.ResolveBrush(design.Background, Brushes.White),
            ClipToBounds = true
        };

        foreach (var element in design.Elements.Where(x => x.Visible))
        {
            element.Normalize();
            var visual = BuildElement(design, element, values);
            visual.Width = PageSetup.MmToDip(element.WidthMm);
            visual.Height = PageSetup.MmToDip(element.HeightMm);
            Canvas.SetLeft(visual, PageSetup.MmToDip(element.Xmm));
            Canvas.SetTop(visual, PageSetup.MmToDip(element.Ymm));
            canvas.Children.Add(visual);
        }

        return new Border
        {
            Width = canvas.Width,
            Height = canvas.Height,
            Background = canvas.Background,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ClipToBounds = true,
            Child = canvas
        };
    }

    private static FrameworkElement BuildElement(
        LabelDesign design,
        LabelDesignElement element,
        IReadOnlyDictionary<string, string>? values)
    {
        var brush = BarcodeLabelPrinter.ResolveBrush(element.Color, Brushes.Black);
        switch (element.Kind)
        {
            case "BARCODE":
            {
                var fieldKey = element.FieldKey.Length == 0 ? "BARCODE" : element.FieldKey;
                var value = Resolve(fieldKey, values);
                // A GS1_LINK element with no valid GTIN must show
                // invalid data, never silently print the raw barcode
                // as if it were a Digital Link.
                if (string.IsNullOrWhiteSpace(value) && fieldKey != "GS1_LINK")
                    value = Resolve("BARCODE", values);
                if (string.IsNullOrWhiteSpace(value) && fieldKey != "GS1_LINK")
                    value = "6281001234562";
                try
                {
                    return new Viewbox
                    {
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = BarcodeLabelPrinter.BuildBarcode(
                            design.Symbology, value,
                            PageSetup.MmToDip(design.ModuleWidth),
                            PageSetup.MmToDip(Math.Min(design.BarHeight, element.HeightMm)),
                            PageSetup.MmToDip(design.QuietZoneMm), brush, Brushes.Transparent)
                    };
                }
                catch (ArgumentException ex)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                        "LabelDesignRenderer.BuildElement");
                    return new TextBlock
                    {
                        Text = AppHost.Localization.GetString(
                            "BarcodeDesign.InvalidBarcodeData", "Invalid barcode data"),
                        Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap
                    };
                }
            }
            case "RECTANGLE":
                return new Border
                {
                    BorderBrush = brush,
                    BorderThickness = new Thickness(0.25),
                    Background = Brushes.Transparent
                };
            case "LINE":
                return new Rectangle
                {
                    Fill = brush,
                    Height = Math.Max(0.5, PageSetup.MmToDip(element.HeightMm)),
                    VerticalAlignment = VerticalAlignment.Center
                };
            case "IMAGE":
                return BuildImage(element.Text);
            default:
            {
                var text = element.Kind == "TEXT"
                    ? element.Text
                    : Resolve(element.FieldKey, values);
                return new TextBlock
                {
                    Text = text,
                    FontFamily = new FontFamily(element.Font),
                    FontSize = element.FontSize * 96 / 72,
                    FontWeight = element.Bold ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = brush,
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
            }
        }
    }

    private static string Resolve(string key, IReadOnlyDictionary<string, string>? values)
        => LabelDesign.ResolveVariable(key, values);

    private static FrameworkElement BuildImage(string source)
    {
        try
        {
            if (source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var comma = source.IndexOf(',');
                if (comma < 0) throw new FormatException("Invalid embedded image.");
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
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "LabelDesignRenderer.BuildImage");
            return new Border { BorderBrush = Brushes.IndianRed, BorderThickness = new Thickness(0.5) };
        }

        return new Border { BorderBrush = Brushes.IndianRed, BorderThickness = new Thickness(0.5) };
    }
}