using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TraceDesk.Core;
using static TraceDesk.Core.HttpInspectorData;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private readonly TabItem imageTab = new() { Header = "Изображение", Visibility = Visibility.Collapsed };
    private readonly Image imagePreview = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly TextBlock imageInfo = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private Exchange? imageEntry;
    private bool decodingImage;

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
