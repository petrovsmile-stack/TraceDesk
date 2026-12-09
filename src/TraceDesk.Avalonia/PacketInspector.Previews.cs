using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Text.Json;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class PacketInspector
{
    private readonly List<SocketMessage> socketRows = [];
    private readonly SocketFrameView socketFrames = new();
    private readonly DataGridCollectionView socketView;
    private readonly ToolTextEditor socketBody = new("Данные сообщения WebSocket", editable: false);
    private Exchange? previewExchange;
    private bool rawPending;
    private SocketHistory? socketHistory;
    private long socketTotal = -1;
    private Task? socketRead;
    private bool socketUpdatesStopped;
    private bool socketReadFailed;
    private bool updatingSocketTable;
    private Exchange? imageExchange;
    private bool imagePending;
    private bool decodingImage;
    private int imageVersion;

    private void SetupPreviews()
    {
        SocketTable.Columns.Add(new DataGridTemplateColumn
        {
            Width = new(32), CellTemplate = new FuncDataTemplate<SocketMessage>((message, _) => DirectionCell(message))
        });
        SocketTable.Columns.Add(new DataGridTextColumn
        {
            Header = "Время", Width = new(108), Binding = new Binding(nameof(SocketMessage.Clock))
        });
        SocketTable.Columns.Add(new DataGridTextColumn
        {
            Header = "Данные", Width = new(1, DataGridLengthUnitType.Star), Binding = new Binding(nameof(SocketMessage.Sample))
        });
        SocketTable.ItemsSource = socketView;
        SocketTable.SelectionChanged += (_, _) =>
        {
            if (!updatingSocketTable) ShowSocketMessage();
        };
        SetupSocketSearch();
        socketBody.Padding = new Thickness(9, 7);
        socketBody.UseInspectorSearch();
        SocketBodyHost.Content = socketBody;
        AttachedToVisualTree += (_, _) =>
        {
            RefreshSocket();
            if (SocketSearch.Text is { Length: > 0 } query && query != appliedSocketQuery) RestartSocketSearch();
            else StartSocketSearch();
            RenderImage();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            CancelSocketSearch();
            ResetImage();
        };
    }

    private static Border DirectionCell(SocketMessage? message)
    {
        var (kind, color, label) = message switch
        {
            { Direction: "К серверу" } => ("ArrowUp", "SocketOutgoing", "Исходящее · к серверу"),
            { Direction: "От сервера" } => ("ArrowDown", "SocketIncoming", "Входящее · от сервера"),
            { Kind: "disconnect" } => ("Disconnect", "Muted", "Соединение закрыто"),
            _ => ("", "Muted", "")
        };
        double size = kind is "ArrowUp" or "ArrowDown" ? 12 : 16;
        var arrow = new IconGlyph
        {
            Kind = kind, Width = size, Height = size, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center
        };
        arrow.Bind(IconGlyph.ForegroundProperty, new DynamicResourceExtension(color));
        var cell = new Border { Child = arrow, Background = Brushes.Transparent };
        ToolTip.SetTip(cell, label);
        AutomationProperties.SetName(cell, label);
        return cell;
    }

    private void UpdatePreviews(Exchange? exchange)
    {
        bool webSocketChanged = (previewExchange?.IsWebSocket == true) != (exchange?.IsWebSocket == true);
        previewExchange = exchange;
        rawPending = true;
        if (raw.Document.TextLength > 0) raw.LoadInspectorText("");
        RawNote.Text = "";
        RawNote.IsVisible = false;
        var history = response ? exchange?.Socket : null;
        bool socketChanged = SelectSocket(history);
        var image = response && exchange is { IsTunnel: false, IsWebSocket: false } &&
            HttpInspectorData.IsImageResponse(exchange) ? exchange : null;
        bool imageChanged = SelectImage(image);
        if (webSocketChanged || socketChanged || imageChanged)
            RefreshTabVisibility(socketChanged && history is not null ? SocketTab :
                imageChanged && image is not null && Tabs.SelectedItem == BodyTab ? ImageTab : null);
        RefreshSocket();
        RenderImage();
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

    private bool SelectSocket(SocketHistory? history)
    {
        if (ReferenceEquals(history, socketHistory)) return false;
        socketHistory = history;
        socketReadFailed = false;
        socketTotal = -1;
        socketRows.Clear();
        appliedSocketQuery = null;
        searchedSocketTotal = 0;
        UpdateSocketTable(() => socketFrames.Update(0, [], replace: true));
        RestartSocketSearch();
        return true;
    }

    private bool SocketTabVisible => Tabs.SelectedItem == SocketTab && IsEffectivelyVisible && this.IsAttachedToVisualTree();

    internal async void RefreshSocket()
    {
        if (socketUpdatesStopped || socketRead != null || !SocketTabVisible ||
            socketHistory is not { } history || !history.HasChangesSince(socketTotal)) return;
        long previous = socketTotal;
        var read = Task.Run(() => history.ReadDelta(previous));
        socketRead = read;
        (long Total, long Dropped, SocketMessage[] Messages)? delta;
        try { delta = await read; }
        catch (Exception ex)
        {
            if (!socketUpdatesStopped && ReferenceEquals(history, socketHistory) && !socketReadFailed)
            {
                socketReadFailed = true;
                SocketCount.Text = "Не удалось прочитать события WebSocket.";
                AppDiagnostics.Error("Чтение событий WebSocket", ex);
            }
            return;
        }
        finally { socketRead = null; }
        if (socketUpdatesStopped || !SocketTabVisible) return;
        if (!ReferenceEquals(history, socketHistory))
        {
            RefreshSocket();
            return;
        }
        if (delta is not { } snapshot) return;
        socketReadFailed = false;
        bool reset = snapshot.Total < previous;
        int retained = reset ? 0 : (int)Math.Clamp(previous - snapshot.Dropped, 0, socketRows.Count);
        socketRows.RemoveRange(0, socketRows.Count - retained);
        socketRows.AddRange(snapshot.Messages);
        socketTotal = snapshot.Total;
        if (reset)
        {
            CancelSocketSearch();
            appliedSocketQuery = null;
            searchedSocketTotal = 0;
        }
        var added = appliedSocketQuery is null ? IndexSocketFrames(snapshot.Messages, socketTotal - snapshot.Messages.LongLength) : [];
        UpdateSocketTable(() => socketFrames.Update(snapshot.Dropped, added, replace: reset));
        StartSocketSearch();
    }

    internal async Task StopSocketUpdates()
    {
        socketUpdatesStopped = true;
        CancelSocketSearch();
        if (socketRead is { } read)
            await read.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
    }

    private static IEnumerable<(long Index, SocketMessage Message)> IndexSocketFrames(IEnumerable<SocketMessage> messages, long start)
    {
        foreach (var message in messages) yield return (start++, message);
    }

    private void UpdateSocketTable(Action change)
    {
        var selected = SocketTable.SelectedItem;
        updatingSocketTable = true;
        try
        {
            change();
            if (selected is not null && !ReferenceEquals(selected, SocketTable.SelectedItem) && socketView.Contains(selected))
                SocketTable.SelectedItem = selected;
            UpdateSocketRows();
        }
        finally { updatingSocketTable = false; }
        if (!ReferenceEquals(selected, SocketTable.SelectedItem)) ShowSocketMessage();
    }

    private void UpdateSocketRows()
    {
        long total = Math.Max(0, socketTotal);
        long dropped = total - socketRows.Count;
        string count = SocketSearch.Text is { Length: > 0 } query
            ? query == appliedSocketQuery ? $"Найдено: {socketView.Count:N0}" : "Поиск…"
            : socketView.Filter is null ? $"Событий: {total:N0}" : $"Показано: {socketView.Count:N0}";
        SocketCount.Text = count +
            (dropped > 0 ? $" · Ранних событий за пределами журнала: {dropped:N0}" : "");
        if (SocketTable.SelectedIndex < 0 && socketView.Count > 0) SocketTable.SelectedIndex = 0;
    }

    private void ShowSocketMessage()
    {
        var message = SocketTable.SelectedItem as SocketMessage;
        SocketDetail.Text = message is { Preview.Length: > 0 } ? message.Detail : "";
        SocketDetail.IsVisible = SocketDetail.Text.Length > 0;
        socketBody.WordWrap = message is { Preview.Length: 0 };
        string content = message?.Content ?? "";
        if (message is { Kind: "text", Preview.Length: > 0 } && TryReadJson(content.TrimStart('\uFEFF'), out var json))
            socketBody.LoadInspectorText(JsonSerializer.Serialize(json, prettyJson), json: true);
        else socketBody.LoadInspectorText(content);
    }

    private bool SelectImage(Exchange? entry)
    {
        if (ReferenceEquals(imageExchange, entry)) return false;
        imageExchange = entry;
        ResetImage();
        return true;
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
