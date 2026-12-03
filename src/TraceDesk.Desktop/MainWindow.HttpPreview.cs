using System.IO;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private readonly TabItem imageTab = new() { Header = "Изображение", Visibility = Visibility.Collapsed };
    private readonly Image imagePreview = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly TextBlock imageInfo = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private Exchange? imageEntry;
    private bool decodingImage;

    private static string ContentType(Packet packet) =>
        packet.Headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value ?? "";

    private static bool IsImageResponse(Exchange row)
    {
        var packet = row.Response;
        if (ContentType(packet).StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return true;
        if (packet.Status == 304 && Path.GetExtension(row.Path).ToLowerInvariant() is
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico" or ".tiff" or ".svg" or ".avif") return true;
        ReadOnlySpan<byte> b = packet.Body;
        return b.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            b.StartsWith(new byte[] { 0xff, 0xd8, 0xff }) || b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8) ||
            (b.Length >= 12 && b.StartsWith("RIFF"u8) && b.Slice(8, 4).SequenceEqual("WEBP"u8));
    }

    private TabItem RawTab(bool response)
    {
        var text = Ui.Text("", true, true);
        text.BorderThickness = new Thickness(0);
        text.Padding = new Thickness(8);
        var note = new TextBlock { Margin = new Thickness(8, 4, 8, 0), TextWrapping = TextWrapping.Wrap };
        var panel = new DockPanel();
        Ui.Dock(panel, note, Dock.Top);
        panel.Children.Add(text);
        void Refresh()
        {
            if (!panel.IsVisible || Selected is not { } row)
            {
                text.Clear();
                note.Text = "";
                return;
            }
            (text.Text, note.Text) = RawMessage(row, response);
            note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            text.Select(0, 0);
            text.ScrollToHome();
        }
        panel.IsVisibleChanged += (_, _) => Refresh();
        Journal.SelectionChanged += (_, _) => { if (panel.IsVisible) Refresh(); };
        return Tab("Raw", panel);
    }

    private static (string Message, string Note) RawMessage(Exchange row, bool response)
    {
        if (row.IsTunnel) return ("", "Для этого TLS-туннеля сохранены только метаданные.");
        var packet = response ? row.Response : row.Request;
        var incoming = row.IncomingRequest;
        byte[] body = packet.Body;
        long length = response ? row.ResponseBytes : row.RequestBytes;
        string type = ContentType(packet);
        string head;
        if (!response && incoming != null)
        {
            head = incoming.Head;
            body = incoming.Body;
            length = incoming.Length;
            type = incoming.ContentType;
        }
        else if (response && incoming != null)
        {
            head = ProxyTransport.ClientResponseHead(packet, row.Request.Method, length, incoming.KeepAlive);
            if (!ProxyTransport.ResponseHasBody(row.Request.Method, packet.Status)) { body = []; length = 0; }
        }
        else
        {
            string target = Uri.TryCreate(packet.Url, UriKind.Absolute, out var uri) ? uri.PathAndQuery : packet.Url;
            string first = response ? $"{packet.HttpVersion} {packet.Status} {packet.StatusText}".TrimEnd() :
                $"{packet.Method} {target} {packet.HttpVersion}";
            head = first + "\r\n" + string.Concat(packet.Headers.Select(h => $"{h.Name}: {h.Value}\r\n")) + "\r\n";
        }
        var notes = new List<string>();
        if (incoming == null) notes.Add("HTTP-представление по данным журнала.");
        if (body.LongLength < length) notes.Add($"Тело усечено: {body.Length:N0} из {length:N0} байт.");
        string? decoded = DecodeText(body, type);
        if (decoded == null) notes.Add("Двоичное тело показано в Base64.");
        return (head + (decoded ?? Convert.ToBase64String(body, Base64FormattingOptions.InsertLineBreaks)), string.Join(" ", notes));
    }

    private static string? DecodeText(byte[] body, string type)
    {
        if (body.Length == 0) return "";
        MediaTypeHeaderValue.TryParse(type, out var mime);
        string media = mime?.MediaType?.ToLowerInvariant() ?? "";
        if ((media.StartsWith("image/") && media != "image/svg+xml") || media.StartsWith("audio/") ||
            media.StartsWith("video/") || media is "application/octet-stream" or "application/pdf") return null;
        try
        {
            Encoding encoding = new UTF8Encoding(false, true);
            if (mime?.CharSet?.Trim('"') is { Length: > 0 } charset)
                encoding = CodePagesEncodingProvider.Instance.GetEncoding(charset, EncoderFallback.ExceptionFallback,
                    DecoderFallback.ExceptionFallback) ?? Encoding.GetEncoding(charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            else if (body.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) encoding = Encoding.Unicode;
            else if (body.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) encoding = Encoding.BigEndianUnicode;
            string value = encoding.GetString(body);
            return value.Any(c => c < ' ' && c is not ('\t' or '\r' or '\n')) ? null : value;
        }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private void SetupImageTab()
    {
        var panel = new DockPanel();
        Ui.Dock(panel, imageInfo, Dock.Bottom);
        panel.Children.Add(imagePreview);
        imageTab.Content = panel;
        ResponseTabs.Items.Add(imageTab);
        panel.IsVisibleChanged += (_, _) => { if (panel.IsVisible) RenderImage(); };
    }

    private void SelectImage(Exchange? entry)
    {
        if (ReferenceEquals(entry, imageEntry)) return;
        imageEntry = entry;
        imagePreview.Source = null;
        imageInfo.Text = "";
        if (entry == null && imageTab.IsSelected) ResponseTabs.SelectedIndex = 1;
        imageTab.Visibility = entry != null ? Visibility.Visible : Visibility.Collapsed;
        if (entry == null) return;
        if (ResponseTabs.SelectedIndex == 1) ResponseTabs.SelectedItem = imageTab;
        if (imageTab.IsSelected) RenderImage();
    }

    private async void RenderImage()
    {
        if (decodingImage || imagePreview.Source != null) return;
        decodingImage = true;
        try
        {
            while (!closing && imageTab.IsSelected && imageEntry is { } entry)
            {
                if (entry.ResponseTruncated) { imageInfo.Text = "Тело усечено лимитом журнала. Для просмотра требуется полное изображение."; return; }
                if (entry.Response.Body.Length == 0)
                {
                    imageInfo.Text = entry.Response.Status == 304
                        ? "HTTP 304. Сервер не прислал изображение. Откройте ответ 200 для этого URL или обновите страницу без кэша."
                        : "Тело ответа пусто.";
                    return;
                }
                imageInfo.Text = "Загрузка изображения…";
                var result = await Task.Run(() => DecodeImage(entry.Response.Body));
                if (!ReferenceEquals(entry, imageEntry)) continue;
                imagePreview.Source = result.Bitmap;
                imageInfo.Text = result.Info;
                return;
            }
        }
        finally { decodingImage = false; }
    }

    private static (BitmapSource? Bitmap, string Info) DecodeImage(byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            var frame = BitmapFrame.Create(input, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            int w = frame.PixelWidth, h = frame.PixelHeight;
            if ((long)w * h > 32_000_000) return (null, $"Размер {w} × {h} превышает лимит предпросмотра в 32 Мп.");
            input.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = input;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (w >= h && w > 2048) image.DecodePixelWidth = 2048;
            else if (h > 2048) image.DecodePixelHeight = 2048;
            image.EndInit();
            image.Freeze();
            return (image, $"{w} × {h} пикс. · {bytes.Length:N0} байт");
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FormatException or ArgumentException or InvalidOperationException or COMException)
        {
            return (null, "Не удалось открыть изображение. Формат не поддерживается или данные повреждены.");
        }
    }
}
