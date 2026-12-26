// ========================================================================
// FILE: Common/Code128.cs
// PROJECT: SHOUTECH ERP — Code-128 barcode encoding, rendering, printing
// ========================================================================

#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;
namespace ShouTech.App.Common
{
    /// <summary>
    /// Code-128 barcode encoder (symbol sets B and C with automatic switching).
    /// Produces the symbol sequence (start, data, checksum, stop) for any
    /// printable-ASCII payload. Non-encodable characters are sanitized to '?'.
    /// </summary>
    public static class Code128
    {
        // Module-width patterns, alternating bar/space, always starting with a bar.
        // Index 106 is the stop symbol (7 modules including the final 2-wide bar).
        private static readonly string[] Patterns =
        {
            "212222","222122","222221","121223","121322","131222","122213","122312","132212","221213",
            "221312","231212","112232","122132","122231","113222","123122","123221","223211","221132",
            "221231","213212","223112","312131","311222","321122","321221","312212","322112","322211",
            "212123","212321","232121","111323","131123","131321","112313","132113","132311","211313",
            "231113","231311","112133","112331","132131","113123","113321","133121","313121","211331",
            "231131","213113","213311","213131","311123","311321","331121","312113","312311","332111",
            "314111","221411","431111","111224","111422","121124","121421","141122","141221","112214",
            "112412","122114","122411","142112","142211","241211","221114","413111","241112","134111",
            "111242","121142","121241","114212","124112","124211","411212","421112","421211","212141",
            "214121","412121","111143","111341","131141","114113","114311","411113","411311","113141",
            "114131","311141","411131","211412","211214","211232","2331112"
        };

        /// <summary>
        /// Encodes <paramref name="data"/> into Code-128 symbol values
        /// (0–105) followed by the stop symbol (106).
        /// </summary>
        public static int[] EncodeToSymbols(string data)
        {
            data ??= string.Empty;
            if (data.Length == 0) data = "0";

            var symbols = new List<int>();
            var i = 0;
            var codeC = false;

            int DigitRun(int pos)
            {
                var n = 0;
                while (pos + n < data.Length && char.IsDigit(data[pos + n])) n++;
                return n;
            }

            // Start symbol: prefer set C when the payload opens with digits.
            var openingRun = DigitRun(0);
            if (openingRun >= 4 || (openingRun >= 2 && openingRun == data.Length))
            {
                symbols.Add(105); // Start C
                codeC = true;
            }
            else
            {
                symbols.Add(104); // Start B
            }

            while (i < data.Length)
            {
                if (codeC)
                {
                    var run = DigitRun(i);

                    if (run >= 2)
                    {
                        var pairs = run / 2;
                        for (var k = 0; k < pairs; k++)
                        {
                            symbols.Add(
                                (data[i] - '0') * 10 + (data[i + 1] - '0'));
                            i += 2;
                        }

                        // An odd trailing digit continues in set B.
                        if (run % 2 == 1)
                        {
                            symbols.Add(100); // Code B
                            codeC = false;
                        }

                        continue;
                    }

                    symbols.Add(100); // Code B
                    codeC = false;
                    continue;
                }

                var digitRun = DigitRun(i);

                if (digitRun >= 4)
                {
                    // Keep an odd-length digit run aligned for set C.
                    if (digitRun % 2 == 1)
                    {
                        symbols.Add(CharToB(data[i]));
                        i++;
                    }

                    symbols.Add(99); // Code C
                    codeC = true;
                    continue;
                }

                var value = CharToB(data[i]);
                symbols.Add(value >= 0 ? value : CharToB('?'));
                i++;
            }

            // Checksum: weighted sum modulo 103.
            var sum = symbols[0];
            for (var k = 1; k < symbols.Count; k++)
                sum += symbols[k] * k;

            symbols.Add(sum % 103);
            symbols.Add(106); // Stop

            return symbols.ToArray();
        }

        private static int CharToB(char c)
        {
            var v = c - 32;
            return v is >= 0 and <= 95 ? v : -1;
        }

        /// <summary>
        /// Renders the barcode as a WPF canvas of bars on a quiet-zone
        /// background. Suitable for on-screen preview and PrintVisual.
        /// Optional brushes let the barcode designer restyle the symbol.
        /// </summary>
        public static FrameworkElement BuildVisual(
            string data,
            double moduleWidth = 2,
            double barHeight = 56,
            double quietZone = 12,
            Brush? barBrush = null,
            Brush? backgroundBrush = null)
        {
            var symbols = EncodeToSymbols(data);

            var totalModules = symbols.Sum(s => Patterns[s].Length == 7
                ? 13
                : 11);

            var canvas = new Canvas
            {
                Width = quietZone * 2 + totalModules * moduleWidth,
                Height = barHeight,
                Background = backgroundBrush ?? Brushes.White
            };

            var bars = barBrush ?? Brushes.Black;
            bars.Freeze();

            var x = quietZone;

            foreach (var symbol in symbols)
            {
                var pattern = Patterns[symbol];
                var bar = true;

                foreach (var w in pattern)
                {
                    var width = (w - '0') * moduleWidth;

                    if (bar)
                    {
                        var rect = new Rectangle
                        {
                            Width = width,
                            Height = barHeight,
                            Fill = bars,
                            SnapsToDevicePixels = true
                        };
                        canvas.Children.Add(rect);
                        Canvas.SetLeft(rect, x);
                        Canvas.SetTop(rect, 0);
                    }

                    x += width;
                    bar = !bar;
                }
            }

            return canvas;
        }

        /// <summary>
        /// Builds a valid EAN-13 value from a numeric prefix and a sequence
        /// number: prefix + zero-padded sequence, completed with the standard
        /// EAN-13 checksum digit. Used by the bulk barcode generator.
        /// </summary>
        public static string BuildEan13(string prefix, long sequence)
        {
            prefix = new string((prefix ?? string.Empty)
                .Where(char.IsDigit)
                .ToArray());

            if (prefix.Length > 12)
                prefix = prefix[..12];

            var body = prefix + sequence.ToString(
                CultureInfo.InvariantCulture)
                .PadLeft(Math.Max(1, 12 - prefix.Length), '0');
            if (body.Length > 12)
                body = body[..12];
            body = body.PadRight(12, '0');

            var sum = 0;
            for (var i = 0; i < 12; i++)
            {
                var digit = body[i] - '0';
                sum += (i % 2 == 0) ? digit : digit * 3;
            }

            var check = (10 - (sum % 10)) % 10;
            return body + check.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Builds and prints item barcode labels through the system print
    /// dialog. Fully offline; no external dependencies.
    /// </summary>
    /// <summary>
    /// Label styling honored by the sheet printer (B4): the subset of
    /// a saved label design (LabelDesign) that applies to sheet
    /// printing. A null style means the historic fixed layout.
    /// </summary>
    public sealed class LabelStyle
    {
        public string Symbology { get; init; } = "CODE128";
        /// <summary>Physical roll-label size in millimetres.</summary>
        public double WidthMm { get; init; } = 38;
        public double HeightMm { get; init; } = 50;
        /// <summary>Narrow-module width in millimetres.</summary>
        public double ModuleWidth { get; init; } = 0.53;
        /// <summary>Bar height in millimetres.</summary>
        public double BarHeight { get; init; } = 11.64;
        /// <summary>Quiet-zone width in millimetres.</summary>
        public double QuietZoneMm { get; init; } = 2;
        public string BarColorName { get; init; } = "Black";
        public string BackgroundName { get; init; } = "White";
        public string TextColorName { get; init; } = "Black";
        public double FontSize { get; init; } = 13;
        public bool Bold { get; init; } = true;
        public bool ShowName { get; init; } = true;
        public bool ShowPrice { get; init; } = true;
        public bool ShowCode { get; init; } = true;
        // All item/company data the owner asked on the label
        // (2026-12-16): company name, phone, address, item code,
        // unit, wholesale price, class, brand, expiry,
        // production and print dates. Values are filled by the
        // printing window from the item + company records.
        public bool ShowCompanyName { get; init; }
        public bool ShowPhone { get; init; }
        public bool ShowAddress { get; init; }
        public bool ShowItemCode { get; init; }
        public bool ShowUnit { get; init; }
        public bool ShowWholesalePrice { get; init; }
        public bool ShowClass { get; init; }
        public bool ShowBrand { get; init; }
        public bool ShowExpiryDate { get; init; }
        public bool ShowProductionDate { get; init; }
        public bool ShowPrintDate { get; init; }
        public string? CompanyName { get; init; }
        public string? Phone { get; init; }
        public string? Address { get; init; }
        public string? ItemCode { get; init; }
        public string? Unit { get; init; }
        public string? WholesalePriceText { get; init; }
        public string? Class { get; init; }
        public string? Brand { get; init; }
        public string? ExpiryDateText { get; init; }
        public string? ProductionDateText { get; init; }
        /// <summary>Free-form designer elements (millimetres).
        /// When present they are the layout; the Show* stacked
        /// rendering above remains for pre-element designs.</summary>
        public List<LabelDesignElement> Elements { get; init; } = new();
    }

    public static class BarcodeLabelPrinter
    {
        /// <summary>The designer's color palette, shared by the
        /// designer window and the sheet printer.</summary>
        public static Brush ResolveBrush(string? name, Brush fallback) => name switch
        {
            "Black" => Brushes.Black,
            "Dark Blue" => Brushes.DarkBlue,
            "Dark Red" => Brushes.DarkRed,
            "Forest Green" => Brushes.ForestGreen,
            "Dim Gray" => Brushes.DimGray,
            "Brown" => Brushes.Brown,
            "White" => Brushes.White,
            "Ivory" => Brushes.Ivory,
            "Light Yellow" => Brushes.LightYellow,
            "White Smoke" => Brushes.WhiteSmoke,
            _ => fallback
        };

        /// <summary>Renders a barcode in the chosen symbology
        /// (CODE39 → Code39 encoder; anything else → Code 128).</summary>
        public static FrameworkElement BuildBarcode(
            string symbology, string code, double moduleWidth, double barHeight,
            double quietZone, Brush barBrush, Brush? backgroundBrush = null)
            => string.Equals(symbology, "CODE39", StringComparison.OrdinalIgnoreCase)
                ? Code39.BuildVisual(code, moduleWidth, barHeight, quietZone, barBrush, backgroundBrush)
                : string.Equals(symbology, "EAN13", StringComparison.OrdinalIgnoreCase)
                    ? Ean13.BuildVisual(code, moduleWidth, barHeight, quietZone, barBrush, backgroundBrush)
                    : Code128.BuildVisual(code, moduleWidth, barHeight, quietZone, barBrush, backgroundBrush);

        /// <summary>
        /// Builds a printable label visual containing the item name,
        /// the Code-128 barcode, the human-readable code and an optional
        /// price line.
        /// </summary>
        public static FrameworkElement BuildLabel(
            string itemName,
            string code,
            string? priceText = null)
            => BuildLabel(itemName, code, priceText, null);

        /// <summary>Styled variant (B4): honors a saved label
        /// design's symbology, sizes, colors and visible elements.</summary>
        public static FrameworkElement BuildLabel(
            string itemName,
            string code,
            string? priceText,
            LabelStyle? style)
            => BuildLabel(itemName, code, priceText, style, null);

        /// <summary>Values variant: the printing window supplies
        /// every label variable (company, item, prices, dates...)
        /// so a free-form design prints the data it was designed
        /// with, not just name/code/price.</summary>
        public static FrameworkElement BuildLabel(
            string itemName,
            string code,
            string? priceText,
            LabelStyle? style,
            IReadOnlyDictionary<string, string>? values)
        {
            if (style == null)
                return BuildHistoricLabel(itemName, code, priceText);

            if (style.Elements is { Count: > 0 })
            {
                var design = new LabelDesign
                {
                    Name = "Print",
                    Symbology = style.Symbology,
                    WidthMm = style.WidthMm,
                    HeightMm = style.HeightMm,
                    ModuleWidth = style.ModuleWidth,
                    BarHeight = style.BarHeight,
                    QuietZoneMm = style.QuietZoneMm,
                    Background = style.BackgroundName,
                    Elements = style.Elements
                };
                var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (values is not null)
                    foreach (var pair in values) data[pair.Key] = pair.Value;
                // Empty caller values must not blank the label:
                // the row's own name/code/price always fill gaps.
                if (!data.TryGetValue("ITEM_NAME", out var n) || string.IsNullOrWhiteSpace(n))
                    data["ITEM_NAME"] = itemName;
                if (!data.TryGetValue("ITEM_CODE", out var c) || string.IsNullOrWhiteSpace(c))
                    data["ITEM_CODE"] = code;
                if (!data.TryGetValue("BARCODE", out var b) || string.IsNullOrWhiteSpace(b))
                    data["BARCODE"] = code;
                if (!data.TryGetValue("SALE_PRICE", out var pr) || string.IsNullOrWhiteSpace(pr))
                    data["SALE_PRICE"] = priceText ?? string.Empty;
                return LabelDesignRenderer.BuildVisual(design, data);
            }

            var textColor = ResolveBrush(style.TextColorName, Brushes.Black);
            var widthDip = Services.PageSetup.MmToDip(Math.Clamp(style.WidthMm, 10, 200));
            var heightDip = Services.PageSetup.MmToDip(Math.Clamp(style.HeightMm, 10, 300));
            var layout = new StackPanel
            {
                Background = ResolveBrush(style.BackgroundName, Brushes.White),
                Width = widthDip,
                Height = heightDip,
                Margin = new Thickness(0),
                ClipToBounds = true
            };

            if (style.ShowName && !string.IsNullOrWhiteSpace(itemName))
            {
                layout.Children.Add(new TextBlock
                {
                    Text = itemName,
                    FontSize = style.FontSize,
                    FontWeight = style.Bold ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = textColor,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = Math.Max(20, widthDip - 8),
                    Margin = new Thickness(4, 4, 4, 4)
                });
            }

            void Line(bool show, string? text, bool bold = false)
            {
                if (!show || string.IsNullOrWhiteSpace(text))
                    return;
                layout.Children.Add(new TextBlock
                {
                    Text = text,
                    FontSize = Math.Max(8, style.FontSize - 2),
                    FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = textColor,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = Math.Max(20, widthDip - 8),
                    Margin = new Thickness(4, 1, 4, 0)
                });
            }
            Line(style.ShowCompanyName, style.CompanyName, bold: true);
            Line(style.ShowPhone, style.Phone);
            Line(style.ShowAddress, style.Address);

            // Fit the symbol inside the physical roll width. A
            // 25 mm label cannot carry an unscaled EAN-width symbol,
            // so the bars scale down instead of spilling onto the
            // neighbouring label.
            layout.Children.Add(new Viewbox
            {
                Width = Math.Max(20, widthDip - 8),
                MaxHeight = Math.Max(20, heightDip - 42),
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = BuildBarcode(
                    style.Symbology, code,
                    Services.PageSetup.MmToDip(Math.Clamp(style.ModuleWidth, 0.1, 3)),
                    Services.PageSetup.MmToDip(Math.Clamp(style.BarHeight, 1, 100)),
                    quietZone: Services.PageSetup.MmToDip(Math.Clamp(style.QuietZoneMm, 0, 20)),
                    barBrush: ResolveBrush(style.BarColorName, Brushes.Black),
                    backgroundBrush: Brushes.Transparent)
            });

            if (style.ShowCode)
            {
                layout.Children.Add(new TextBlock
                {
                    Text = code,
                    FontSize = Math.Max(9, style.FontSize - 1),
                    FontFamily = new FontFamily("Consolas"),
                    Foreground = textColor,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }

            if (style.ShowPrice && !string.IsNullOrWhiteSpace(priceText))
            {
                layout.Children.Add(new TextBlock
                {
                    Text = priceText,
                    FontSize = Math.Max(9, style.FontSize - 1),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = textColor,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            Line(style.ShowItemCode, style.ItemCode);
            Line(style.ShowUnit, style.Unit);
            Line(style.ShowWholesalePrice, style.WholesalePriceText);
            Line(style.ShowClass, style.Class);
            Line(style.ShowBrand, style.Brand);
            Line(style.ShowExpiryDate, style.ExpiryDateText);
            Line(style.ShowProductionDate, style.ProductionDateText);
            Line(style.ShowPrintDate,
                AppClock.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

            return layout;
        }

        /// <summary>Prints a whole print schedule: many different
        /// labels (each with its own copies) on one page flow.
        /// Used by Print Barcode's essential print schedule.</summary>
        public static bool PrintSchedule(
            Window? owner, string jobTitle,
            IReadOnlyList<(string Name, string Code, string? Price, int Copies, LabelStyle? Style,
                IReadOnlyDictionary<string, string>? Values)> labels,
            int columns = 3, string? printerName = null)
        {
            if (labels.Count == 0)
                return false;
            var dialog = new PrintDialog();
            ShouTech.App.Services.PrintSetSvc.SelectPrinter(dialog, printerName);
            bool? result;
            try { result = dialog.ShowDialog(); }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Code128.PrintSchedule");
                MessageBox.Show(owner, ex.Message, jobTitle, MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            if (result != true) return false;
            var page = new WrapPanel { Background = Brushes.White, Margin = new Thickness(16) };
            foreach (var label in labels)
                for (var i = 0; i < Math.Clamp(label.Copies, 1, 500); i++)
                    page.Children.Add(BuildLabel(label.Name, label.Code, label.Price, label.Style, label.Values));
            page.Measure(new Size(760, double.PositiveInfinity));
            page.Arrange(new Rect(new Point(0, 0), page.DesiredSize));
            try
            {
                ShouTech.App.Services.PrintSetSvc.PrintElement(dialog, page, jobTitle);
                return true;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Code128.PrintSchedule");
                MessageBox.Show(owner, ex.Message, jobTitle, MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private static StackPanel BuildHistoricLabel(
            string itemName,
            string code,
            string? priceText)
        {
            var layout = new StackPanel
            {
                Background = Brushes.White,
                Margin = new Thickness(12)
            };

            if (!string.IsNullOrWhiteSpace(itemName))
            {
                layout.Children.Add(new TextBlock
                {
                    Text = itemName,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.Black,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 320,
                    Margin = new Thickness(0, 0, 0, 4)
                });
            }

            layout.Children.Add(Code128.BuildVisual(code, 2, 56));

            layout.Children.Add(new TextBlock
            {
                Text = code,
                FontSize = 12,
                FontFamily = new FontFamily("Consolas"),
                Foreground = Brushes.Black,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            });

            if (!string.IsNullOrWhiteSpace(priceText))
            {
                layout.Children.Add(new TextBlock
                {
                    Text = priceText,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.Black,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            layout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            layout.Arrange(new Rect(layout.DesiredSize));

            return layout;
        }

        /// <summary>
        /// Builds one printable page visual containing several copies of the
        /// same label laid out in fixed columns. Used by "Print Barcode"
        /// (print N copies of one item) and by the bulk generator.
        /// </summary>
        public static FrameworkElement BuildCopiesPage(
            string itemName,
            string code,
            string? priceText,
            int copies,
            int columns = 3,
            string? printerName = null)
        {
            if (copies < 1) copies = 1;
            if (columns < 1) columns = 1;

            var page = new WrapPanel
            {
                Background = Brushes.White,
                Margin = new Thickness(16)
            };

            for (var i = 0; i < copies; i++)
            {
                page.Children.Add(BuildLabel(itemName, code, priceText));
            }

            page.Measure(new Size(760, double.PositiveInfinity));
            page.Arrange(new Rect(new Point(0, 0), page.DesiredSize));

            return page;
        }

        /// <summary>
        /// Shows the system print dialog and prints the label when the user
        /// confirms. Returns true when the label was sent to the printer.
        /// </summary>
        public static bool Print(
            Window? owner,
            string jobTitle,
            string itemName,
            string code,
            string? priceText = null,
            string? printerName = null)
        {
            var dialog = new PrintDialog();
            ShouTech.App.Services.PrintSetSvc.SelectPrinter(dialog, printerName);

            bool? result;
            try
            {
                result = dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Code128.Print");
                MessageBox.Show(
                    owner,
                    ex.Message,
                    jobTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }

            if (result != true) return false;

            var label = BuildLabel(itemName, code, priceText);

            try
            {
                ShouTech.App.Services.PrintSetSvc.PrintElement(dialog, label, jobTitle);
                return true;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Code128.Print");
                MessageBox.Show(
                    owner,
                    ex.Message,
                    jobTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }
        }

        /// <summary>
        /// Shows the system print dialog and prints <paramref name="copies"/>
        /// copies of the same label on one page when the user confirms.
        /// Returns true when the page was sent to the printer.
        /// </summary>
        public static bool PrintCopies(
            Window? owner,
            string jobTitle,
            string itemName,
            string code,
            string? priceText,
            int copies,
            int columns = 3,
            string? printerName = null)
        {
            if (copies <= 1)
                return Print(owner, jobTitle, itemName, code, priceText, printerName);

            var dialog = new PrintDialog();
            ShouTech.App.Services.PrintSetSvc.SelectPrinter(dialog, printerName);

            bool? result;
            try
            {
                result = dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Code128.PrintCopies");
                MessageBox.Show(
                    owner,
                    ex.Message,
                    jobTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }

            if (result != true) return false;

            var page = BuildCopiesPage(itemName, code, priceText, copies, columns);

            try
            {
                ShouTech.App.Services.PrintSetSvc.PrintElement(dialog, page, jobTitle);
                return true;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Code128.PrintCopies");
                MessageBox.Show(
                    owner,
                    ex.Message,
                    jobTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }
        }

        /// <summary>Formats a price line for the label, or null when no price.</summary>
        public static string? FormatPrice(decimal? price, string? currency)
        {
            if (price is null or <= 0) return null;

            var amount = price.Value.ToString("0.##", CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(currency)
                ? amount
                : amount + " " + currency;
        }
    }

    // Code 39 encoder retained as a separate public type in the shared barcode module.
/// <summary>
    /// Code-39 encoder. Each character is 9 elements (bar/space
    /// alternating, starting and ending with a bar); a wide element
    /// is 3 narrow units. The pattern table is the AIM/Code-39
    /// standard set (cross-checked against ZXing's
    /// CHARACTER_ENCODINGS). Supported characters: 0-9, A-Z, and
    /// - . space $ / + %. Input is upper-cased; characters outside
    /// the set are dropped (Code 39 cannot represent them). The
    /// start/stop character '*' is added by the encoder.
    /// </summary>
    public static class Code39
    {
        // Element widths per character: 9 digits, 1 = narrow, 3 = wide,
        // alternating bar/space starting with a bar.
        private static readonly Dictionary<char, string> Patterns = new()
        {
            ['0'] = "111331311", ['1'] = "311311113", ['2'] = "113311113",
            ['3'] = "313311111", ['4'] = "111331113", ['5'] = "311331111",
            ['6'] = "113331111", ['7'] = "111311313", ['8'] = "311311311",
            ['9'] = "113311311",
            ['A'] = "311113113", ['B'] = "113113113", ['C'] = "313113111",
            ['D'] = "111133113", ['E'] = "311133111", ['F'] = "113133111",
            ['G'] = "111113313", ['H'] = "311113311", ['I'] = "113113311",
            ['J'] = "111133311", ['K'] = "311111133", ['L'] = "113111133",
            ['M'] = "313111131", ['N'] = "111131133", ['O'] = "311131131",
            ['P'] = "113131131", ['Q'] = "111111333", ['R'] = "311111331",
            ['S'] = "113111331", ['T'] = "111131331", ['U'] = "331111113",
            ['V'] = "133111113", ['W'] = "333111111", ['X'] = "131131113",
            ['Y'] = "331131111", ['Z'] = "133131111",
            ['-'] = "131111313", ['.'] = "331111311", [' '] = "133111311",
            ['$'] = "131313111", ['/'] = "131311313", ['+'] = "131113313",
            ['%'] = "111313313", ['*'] = "131131311"
        };

        /// <summary>The characters Code 39 can encode (input is
        /// upper-cased before filtering).</summary>
        public static string Sanitize(string data)
        {
            if (string.IsNullOrEmpty(data))
                return string.Empty;
            return new string(data.ToUpperInvariant().Where(c => Patterns.ContainsKey(c) && c != '*').ToArray());
        }

        public static bool CanEncode(string data) => Sanitize(data).Length > 0;

        /// <summary>Element-width patterns for '*' + data + '*',
        /// one 9-digit string per character.</summary>
        public static IReadOnlyList<string> EncodeToPatterns(string data)
        {
            var clean = Sanitize(data);
            if (clean.Length == 0)
                throw new ArgumentException(
                    "The value contains no characters Code 39 can encode.", nameof(data));
            var result = new List<string>(clean.Length + 2) { Patterns['*'] };
            foreach (var c in clean)
                result.Add(Patterns[c]);
            result.Add(Patterns['*']);
            return result;
        }

        /// <summary>
        /// Renders the barcode as a WPF canvas of bars on a quiet-zone
        /// background — the same rendering contract as
        /// Code128.BuildVisual, so callers can switch symbologies
        /// freely. Characters are separated by one narrow space.
        /// </summary>
        public static FrameworkElement BuildVisual(
            string data,
            double moduleWidth = 2,
            double barHeight = 56,
            double quietZone = 12,
            Brush? barBrush = null,
            Brush? backgroundBrush = null)
        {
            var patterns = EncodeToPatterns(data);
            var gap = moduleWidth; // one narrow unit between characters
            var elementUnits = patterns.Sum(p => p.Sum(d => d - '0'));
            var totalWidth = quietZone * 2 + (elementUnits + patterns.Count - 1) * moduleWidth;

            var canvas = new Canvas
            {
                Width = totalWidth,
                Height = barHeight,
                Background = backgroundBrush ?? Brushes.White
            };

            var bars = barBrush ?? Brushes.Black;
            bars.Freeze();

            var x = quietZone;
            foreach (var pattern in patterns)
            {
                var bar = true;
                foreach (var d in pattern)
                {
                    var width = (d - '0') * moduleWidth;
                    if (bar)
                    {
                        var rect = new Rectangle
                        {
                            Width = width,
                            Height = barHeight,
                            Fill = bars,
                            SnapsToDevicePixels = true
                        };
                        canvas.Children.Add(rect);
                        Canvas.SetLeft(rect, x);
                        Canvas.SetTop(rect, 0);
                    }
                    x += width;
                    bar = !bar;
                }
                x += gap;
            }

            return canvas;
        }
    }

    /// <summary>EAN-13 (GS1) encoder/renderer: 12 digits gain the
    /// standard check digit, 13 digits must already carry a valid
    /// one; anything else is refused so a label never prints a
    /// symbol scanners reject.</summary>
    public static class Ean13
    {
        private static readonly string[] L =
            { "0001101","0011001","0010011","0111101","0100011","0110001","0101111","0111011","0110111","0001011" };
        private static readonly string[] G =
            { "0100111","0110011","0011011","0100001","0011101","0111001","0000101","0010001","0001001","0010111" };
        private static readonly string[] R =
            { "1110010","1100110","1101100","1000010","1011100","1001110","1010000","1000100","1001000","1110100" };
        private static readonly string[] Parity =
            { "LLLLLL","LLGLGG","LLGGLG","LLGGGL","LGLLGG","LGGLLG","LGGGLL","LGLGLG","LGLGGL","LGGLGL" };

        public static string Normalize(string data)
        {
            var digits = new string((data ?? string.Empty).Where(char.IsDigit).ToArray());
            if (digits.Length == 12)
                return Code128.BuildEan13(digits, 0)[..13];
            if (digits.Length != 13)
                throw new ArgumentException("EAN-13 needs 12 or 13 digits.", nameof(data));
            var body = digits[..12];
            if (Code128.BuildEan13(body, 0) != digits)
                throw new ArgumentException("EAN-13 check digit is invalid.", nameof(data));
            return digits;
        }

        /// <summary>95-module bit pattern (1 = bar).</summary>
        public static string EncodeToModules(string data)
        {
            var code = Normalize(data);
            var parity = Parity[code[0] - '0'];
            var bits = new System.Text.StringBuilder("101");
            for (var i = 0; i < 6; i++)
                bits.Append(parity[i] == 'L' ? L[code[1 + i] - '0'] : G[code[1 + i] - '0']);
            bits.Append("01010");
            for (var i = 0; i < 6; i++)
                bits.Append(R[code[7 + i] - '0']);
            bits.Append("101");
            return bits.ToString();
        }

        public static FrameworkElement BuildVisual(
            string data, double moduleWidth = 2, double barHeight = 56,
            double quietZone = 12, Brush? barBrush = null, Brush? backgroundBrush = null)
        {
            var modules = EncodeToModules(data);
            var canvas = new Canvas
            {
                Width = quietZone * 2 + modules.Length * moduleWidth,
                Height = barHeight,
                Background = backgroundBrush ?? Brushes.White
            };
            var bars = barBrush ?? Brushes.Black;
            bars.Freeze();
            for (var i = 0; i < modules.Length; i++)
            {
                if (modules[i] != '1') continue;
                var rect = new Rectangle
                {
                    Width = moduleWidth, Height = barHeight, Fill = bars,
                    SnapsToDevicePixels = true
                };
                canvas.Children.Add(rect);
                Canvas.SetLeft(rect, quietZone + i * moduleWidth);
                Canvas.SetTop(rect, 0);
            }
            return canvas;
        }
    }

}
