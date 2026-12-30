using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ShouTech.Tools.Ui;

/// <summary>
/// Standalone company-contact chat (stage 14). Dongle number and
/// company information attach automatically with no notice, preview
/// or special approval (Man 2026-12-30) and are not shown here.
/// Images: pick, paste or drop; thumbnail and remove before sending;
/// compressed and size-limited; kept in the local record and shown
/// on both sides once the company server exists. Until then every
/// message waits locally and the window says nothing was sent.
/// </summary>
public sealed class SuppWin : Window
{
    private readonly string _installDir;
    private readonly SupportStore _store = new();
    private readonly ListBox _chat = new();
    private readonly TextBox _input = new() { AcceptsReturn = true, Height = 64 };
    private readonly WrapPanel _pending = new();
    private readonly List<(string Name, byte[] Data)> _images = new();
    private readonly TextBlock _status = Ui.Label("");

    public SuppWin(string installDir)
    {
        _installDir = installDir;
        var win = Ui.Win("supp.title");
        Title = win.Title;
        Width = win.Width;
        Height = win.Height;
        WindowStartupLocation = win.WindowStartupLocation;
        FlowDirection = win.FlowDirection;
        FontFamily = win.FontFamily;
        FontSize = win.FontSize;
        AllowDrop = true;
        Drop += OnDrop;
        PreviewKeyDown += OnPasteKey;

        var layout = new DockPanel { Margin = new Thickness(8) };
        var bottom = new StackPanel();
        bottom.Children.Add(Ui.Label(Loc.T("imglimit")));
        bottom.Children.Add(_pending);
        _input.Text = "";
        bottom.Children.Add(_input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Btn("attach", OnAttach));
        buttons.Children.Add(Ui.Btn("send", OnSend));
        buttons.Children.Add(Ui.Btn("close", (_, _) => Close()));
        bottom.Children.Add(buttons);
        bottom.Children.Add(_status);
        DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(bottom);
        layout.Children.Add(_chat);
        Content = layout;
        RefreshChat();
    }

    private void RefreshChat()
    {
        _chat.Items.Clear();
        foreach (var message in _store.Messages)
        {
            var panel = new StackPanel { Margin = new Thickness(4) };
            var who = message.Direction == "out" ? Loc.T("you") : Loc.T("company");
            var ticket = message.TicketId.Length > 0
                ? " · " + Loc.F("ticket", message.TicketId) : "";
            panel.Children.Add(new TextBlock
            {
                Text = $"{who} · {message.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}{ticket}" +
                       (message.State == "waiting" ? " · …" : ""),
                FontWeight = FontWeights.Bold,
            });
            if (message.Text.Length > 0)
                panel.Children.Add(new TextBlock
                {
                    Text = message.Text,
                    TextWrapping = TextWrapping.Wrap,
                });
            foreach (var image in message.Images)
            {
                try
                {
                    panel.Children.Add(new Image
                    {
                        Source = Thumb(_store.ReadImage(image), 320),
                        MaxHeight = 240,
                        HorizontalAlignment = HorizontalAlignment.Left,
                    });
                }
                catch (Exception ex) when (ex is IOException or NotSupportedException)
                {
                    panel.Children.Add(Ui.Label(image.FileName));
                }
            }
            _chat.Items.Add(panel);
        }
        if (_chat.Items.Count > 0)
            _chat.ScrollIntoView(_chat.Items[^1]);
    }

    private static BitmapImage Thumb(byte[] data, int width)
    {
        var image = new BitmapImage();
        using var stream = new MemoryStream(data);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = width;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>Compresses to JPEG, max dimension 1600, quality 80.</summary>
    internal static byte[] Compress(byte[] data)
    {
        var source = Thumb(data, 0);
        BitmapSource bitmap = source;
        var scale = Math.Min(1.0, 1600.0 / Math.Max(source.PixelWidth, source.PixelHeight));
        if (scale < 1.0)
            bitmap = new TransformedBitmap(source,
                new System.Windows.Media.ScaleTransform(scale, scale));
        var encoder = new JpegBitmapEncoder { QualityLevel = 80 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        var compressed = stream.ToArray();
        return compressed.Length < data.Length ? compressed : data;
    }

    private void AddImage(string name, byte[] data)
    {
        try
        {
            var compressed = Compress(data);
            var (ok, reason) = ImageRules.Validate(compressed);
            if (!ok)
            {
                _status.Text = reason;
                return;
            }
            if (_images.Count >= ImageRules.MaxPerMessage)
            {
                _status.Text = Loc.T("imglimit");
                return;
            }
            _images.Add((name, compressed));
            RefreshPending();
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException)
        {
            _status.Text = ex.Message;
        }
    }

    private void RefreshPending()
    {
        _pending.Children.Clear();
        for (var i = 0; i < _images.Count; i++)
        {
            var index = i;
            var cell = new StackPanel { Margin = new Thickness(4) };
            cell.Children.Add(new Image
            {
                Source = Thumb(_images[i].Data, 96),
                Height = 72,
            });
            var remove = new Button { Content = Loc.T("remove") };
            remove.Click += (_, _) =>
            {
                _images.RemoveAt(index);
                RefreshPending();
            };
            cell.Children.Add(remove);
            _pending.Children.Add(cell);
        }
    }

    private void OnAttach(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp",
        };
        if (dialog.ShowDialog(this) != true)
            return;
        foreach (var file in dialog.FileNames)
            AddImage(Path.GetFileName(file), File.ReadAllBytes(file));
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            foreach (var file in files)
                AddImage(Path.GetFileName(file), File.ReadAllBytes(file));
        else if (e.Data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
            AddImage("dropped.png", EncodePng(bitmap));
    }

    private void OnPasteKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control ||
            !Clipboard.ContainsImage())
            return;
        var bitmap = Clipboard.GetImage();
        if (bitmap is not null)
            AddImage("pasted.png", EncodePng(bitmap));
    }

    private static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private async void OnSend(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_input.Text.Trim().Length == 0 && _images.Count == 0)
                return;
            _store.AddOutgoing(_input.Text.Trim(), _images.ToArray());
            _input.Text = "";
            _images.Clear();
            RefreshPending();
            RefreshChat();

            var config = ToolConfig.Read();
            if (!config.SupportConfigured)
            {
                // No company server yet: say so, never claim sending.
                _status.Text = Loc.T("waiting");
                return;
            }
            var identity = IdentityRead.Read(_installDir);
            await SupportSender.FlushAsync(_store,
                new HttpSupportTransport(config.SupportEndpoint), identity);
            var ticket = _store.Messages.LastOrDefault(m => m.TicketId.Length > 0)?.TicketId ?? "";
            _status.Text = Loc.F("sent", ticket);
            RefreshChat();
        }
        catch (Exception ex)
        {
            Ui.Error(this, ex);
        }
    }
}
