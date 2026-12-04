using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Collections.ObjectModel;
using System.Text.Json;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class PacketInspector
{
    private readonly ObservableCollection<SocketMessage> socketRows = [];
    private readonly ToolTextEditor socketBody = new("Данные сообщения WebSocket", editable: false);
    private Exchange? previewExchange;
    private bool rawPending;
    private SocketHistory? socketHistory;
    private long socketTotal = -1;
    private Exchange? imageExchange;
    private bool imagePending;
    private bool decodingImage;
    private int imageVersion;

    private void SetupPreviews()
    {
        SocketTable.Columns.Add(new DataGridTextColumn
        {
            Header = "Время", Width = new(108), Binding = new Binding(nameof(SocketMessage.Clock))
        });
        SocketTable.Columns.Add(new DataGridTemplateColumn
        {
            Width = new(30), CellTemplate = new FuncDataTemplate<SocketMessage>((message, _) => DirectionCell(message))
        });
        SocketTable.Columns.Add(new DataGridTextColumn
        {
            Header = "Данные", Width = new(1, DataGridLengthUnitType.Star), Binding = new Binding(nameof(SocketMessage.Sample))
        });
        SocketTable.ItemsSource = socketRows;
        SocketTable.SelectionChanged += (_, _) => ShowSocketMessage();
        socketBody.Padding = new Thickness(9, 7);
        socketBody.UseInspectorSearch();
        SocketBodyHost.Content = socketBody;
        AttachedToVisualTree += (_, _) =>
        {
            RefreshSocket();
            RenderImage();
        };
        DetachedFromVisualTree += (_, _) => ResetImage();
    }

    private static TextBlock DirectionCell(SocketMessage? message)
    {
        var (glyph, color, label) = message switch
        {
            { Direction: "К серверу" } => ("↑", "SocketOutgoing", "К серверу"),
            { Direction: "От сервера" } => ("↓", "SocketIncoming", "От сервера"),
            { Kind: "disconnect" } => ("×", "Muted", "Соединение закрыто"),
            _ => ("", "Muted", "")
        };
        var arrow = new TextBlock
        {
            Text = glyph, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center
        };
        arrow.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(color));
        ToolTip.SetTip(arrow, label);
        AutomationProperties.SetName(arrow, label);
        return arrow;
    }

    private void UpdatePreviews(Exchange? exchange)
    {
        previewExchange = exchange;
        rawPending = true;
        if (raw.Document.TextLength > 0) raw.LoadInspectorText("");
        RawNote.Text = "";
        RawNote.IsVisible = false;
        if (response)
        {
            var history = exchange?.Socket;
            SelectSocket(history);
            SelectImage(exchange is { IsTunnel: false } && history is null &&
                HttpInspectorData.IsImageResponse(exchange) ? exchange : null);
        }
        RefreshRaw();
    }

    private void RefreshRaw()
    {
        if (!rawPending || Tabs.SelectedItem != RawTab) return;
        rawPending = false;
        if (previewExchange is not { } entry) return;
        try
        {
            var (text, note) = HttpInspectorData.RawMessage(entry, response);
            raw.LoadInspectorText(text);
            RawNote.Text = note;
        }
        catch (JournalEntryExpiredException) { RawNote.Text = "Запись удалена из журнала."; }
        RawNote.IsVisible = RawNote.Text.Length > 0;
    }

    private void SelectSocket(SocketHistory? history)
    {
        if (ReferenceEquals(history, socketHistory)) return;
        socketHistory = history;
        socketTotal = -1;
        socketRows.Clear();
        SocketCount.Text = "";
        if (history is not null)
        {
            SocketTab.IsVisible = true;
            Tabs.SelectedItem = SocketTab;
            RefreshSocket();
        }
        else
        {
            if (Tabs.SelectedItem == SocketTab) Tabs.SelectedItem = BodyTab;
            SocketTab.IsVisible = false;
        }
    }

    internal void RefreshSocket()
    {
        if (Tabs.SelectedItem != SocketTab || !IsEffectivelyVisible ||
            socketHistory?.ReadDelta(socketTotal) is not { } snapshot) return;
        long dropped = snapshot.Dropped;
        int retained = (int)Math.Clamp(socketTotal - dropped, 0, socketRows.Count);
        if (retained == 0) socketRows.Clear();
        else while (socketRows.Count > retained) socketRows.RemoveAt(0);
        foreach (var message in snapshot.Messages) socketRows.Add(message);
        socketTotal = snapshot.Total;
        SocketCount.Text = $"Событий: {socketTotal}" +
            (dropped > 0 ? $" · Ранних событий за пределами журнала: {dropped}" : "");
        if (SocketTable.SelectedIndex < 0 && socketRows.Count > 0) SocketTable.SelectedIndex = 0;
    }

    private void ShowSocketMessage()
    {
        var message = SocketTable.SelectedItem as SocketMessage;
        SocketDetail.Text = message is { Preview.Length: > 0 } ? message.Detail : "";
        string content = message?.Content ?? "";
        if (message is { Kind: "text", Preview.Length: > 0 } && TryReadJson(content.TrimStart('\uFEFF'), out var json))
            socketBody.LoadInspectorText(JsonSerializer.Serialize(json, prettyJson), json: true);
        else socketBody.LoadInspectorText(content);
    }

    private void SelectImage(Exchange? entry)
    {
        if (ReferenceEquals(imageExchange, entry)) return;
        imageExchange = entry;
        ResetImage();
        if (entry is null && Tabs.SelectedItem == ImageTab) Tabs.SelectedItem = BodyTab;
        ImageTab.IsVisible = entry is not null;
        if (entry is not null && Tabs.SelectedItem == BodyTab) Tabs.SelectedItem = ImageTab;
        RenderImage();
    }

    private void ResetImage()
    {
        imageVersion++;
        imagePending = imageExchange is not null;
        var previous = PreviewImage.Source as Bitmap;
        PreviewImage.Source = null;
        previous?.Dispose();
        ImageInfo.Text = "";
    }

    private async void RenderImage()
    {
        if (decodingImage) return;
        decodingImage = true;
        try
        {
            while (imagePending && Tabs.SelectedItem == ImageTab && this.IsAttachedToVisualTree() && imageExchange is { } entry)
            {
                imagePending = false;
                var bytes = entry.Response.Body;
                if (entry.ResponseTruncated)
                {
                    ImageInfo.Text = "Тело усечено лимитом журнала. Для просмотра требуется полное изображение.";
                    return;
                }
                if (bytes.Length == 0)
                {
                    ImageInfo.Text = entry.Response.Status == 304
                        ? "HTTP 304. Сервер не прислал изображение. Откройте ответ 200 для этого URL или обновите страницу без кэша."
                        : "Тело ответа пусто.";
                    return;
                }
                ImageInfo.Text = "Загрузка изображения…";
                int version = imageVersion;
                var result = await Task.Run(() => DecodeImage(bytes));
                if (version != imageVersion)
                {
                    result.Bitmap?.Dispose();
                    continue;
                }
                PreviewImage.Source = result.Bitmap;
                ImageInfo.Text = result.Info;
            }
        }
        catch (JournalEntryExpiredException) { ImageInfo.Text = "Запись удалена из журнала."; }
        finally { decodingImage = false; }
    }

    private static (Bitmap? Bitmap, string Info) DecodeImage(byte[] bytes)
    {
        const string unreadable = "Не удалось открыть изображение. Формат не поддерживается или данные повреждены.";
        try
        {
            using var header = new MemoryStream(bytes, writable: false);
            using var codec = SKCodec.Create(header);
            if (codec is null) return (null, unreadable);
            int width = codec.Info.Width, height = codec.Info.Height;
            if ((long)width * height > 32_000_000)
                return (null, $"Размер {width} × {height} превышает лимит предпросмотра в 32 Мп.");
            using var input = new MemoryStream(bytes, writable: false);
            const int maxSide = 2048;
            var image = width >= height && width > maxSide ? Bitmap.DecodeToWidth(input, maxSide)
                : height > maxSide ? Bitmap.DecodeToHeight(input, maxSide)
                : new Bitmap(input);
            return (image, $"{width} × {height} пикс. · {bytes.Length:N0} байт");
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FormatException or ArgumentException or InvalidOperationException)
        {
            return (null, unreadable);
        }
    }
}
