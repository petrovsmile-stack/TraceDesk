using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class PacketInspector : UserControl
{
    private static readonly JsonDocumentOptions jsonOptions = new() { AllowTrailingCommas = true, MaxDepth = 256 };
    private static readonly JsonSerializerOptions prettyJson = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = 256
    };
    private static readonly string newline = Environment.NewLine;
    private readonly ToolTextEditor headers = new("Заголовки", editable: false, language: "", wordWrap: true);
    private readonly ToolTextEditor body = new("Тело", editable: false);
    private readonly ToolTextEditor raw = new("Raw", editable: false, language: "");
    private bool response;
    private bool journalLayout;
    private bool directionOnly;
    private JsonElement? jsonBody;
    private string? bodyIssue;
    private string transformCaption = "";
    private string? transformUrl;
    private bool treeNeedsRefresh;
    private bool bodyPending;
    private bool jsonContentType;

    internal event EventHandler<RoutedEventArgs>? TreeWrapClicked;

    public PacketInspector()
    {
        InitializeComponent();
        TreeWrap.Click += (_, e) => TreeWrapClicked?.Invoke(this, e);
        AttachEditor(BodyTab, body, json: true);
        AttachEditor(RawHost, raw, json: false);
        raw.Options.EnableHyperlinks = false;
        raw.Options.EnableEmailHyperlinks = false;
        socketView = new DataGridCollectionView(socketFrames);
        SetupPreviews();
        Tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != Tabs) return;
            if (Tabs.SelectedItem != SocketTab) CloseSocketSearch();
            RefreshSelectedBody();
            RefreshTree();
            RefreshTimings();
            RefreshRaw();
            RefreshSocket();
            RenderImage();
            UpdateHeading();
        };
        SizeChanged += (_, _) => UpdateHeading();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                SocketSearchPanel.IsVisible && !socketBody.IsKeyboardFocusWithin)
            {
                CloseSocketSearch(focusTable: true);
                e.Handled = true;
                return;
            }
            if (e.Key != Key.F || e.KeyModifiers != (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) return;
            if (Tabs.SelectedItem == SocketTab && !socketBody.IsKeyboardFocusWithin)
            {
                OpenSocketSearch();
                e.Handled = true;
                return;
            }
            if (journalLayout && Tabs.SelectedItem == HeadersTab)
            {
                if (!HeaderSearchView.IsVisible)
                {
                    headers.LoadInspectorText(HeaderRows.Text);
                    HeaderScroll.IsVisible = false;
                    HeaderSearchView.IsVisible = true;
                }
                headers.Find();
                e.Handled = true;
                return;
            }
            var editor = Tabs.SelectedItem == RawTab ? raw : (Tabs.SelectedItem as TabItem)?.Content as ToolTextEditor;
            if (editor is null || editor.IsKeyboardFocusWithin) return;
            editor.Find();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void CloseHeaderSearch(object? sender, RoutedEventArgs e)
    {
        if (!HeaderSearchView.IsVisible) return;
        headers.CloseFind();
        HeaderSearchView.IsVisible = false;
        HeaderScroll.IsVisible = true;
        headers.LoadInspectorText("");
    }

    internal void Configure(bool isResponse, bool journal = false)
    {
        response = isResponse;
        journalLayout = journal;
        PacketCaption.IsVisible = Caption.IsVisible = journal;
        PacketDirection.Kind = response ? "Response" : "Request";
        PacketDirection.Bind(IconGlyph.ForegroundProperty, new DynamicResourceExtension(response ? "Live" : "Accent"));
        if (journal)
        {
            Tabs.Classes.Add("packetTabs");
            SetExpansion(null, stacked: false);
            Tabs.Items.Remove(QueryTab);
            headers.UseInspectorSearch();
            HeaderSearchHost.Content = headers;
        }
        else AttachEditor(HeadersTab, headers, json: false);
        Caption.Text = response ? "Ответ" : "Запрос";
        AutomationProperties.SetName(HeaderRows, $"{Caption.Text} · Заголовки");
        AutomationProperties.SetName(headers, $"{Caption.Text} · Заголовки");
        AutomationProperties.SetName(body, $"{Caption.Text} · Тело");
        AutomationProperties.SetName(BodyTree, $"{Caption.Text} · Дерево JSON");
        if (response)
        {
            Tabs.Items.Remove(ParametersTab);
            TimingTab.IsVisible = true;
            if (!journal)
            {
                QueryTab.IsVisible = true;
                SetupJsonQueries();
            }
            Tabs.SelectedIndex = 1;
        }
    }

    internal void SetExpansion(PacketInspector? expanded, bool stacked)
    {
        bool collapsed = expanded != null && expanded != this;
        Tabs.Classes.Set("headerOnly", collapsed && stacked);
        directionOnly = collapsed && !stacked;
        UpdateHeading();
        string action = expanded == this ? "Восстановить пропорции запроса и ответа"
            : response ? "Развернуть ответ" : "Развернуть запрос";
        ToolTip.SetTip(PacketCaption, action);
        AutomationProperties.SetName(PacketCaption, action);
    }

    internal void SetWrap(bool wrap)
    {
        Parameters.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        raw.SetCurrentValue(AvaloniaEdit.TextEditor.WordWrapProperty, wrap);
        TreeWrap.IsChecked = wrap;
    }

    internal void Show(Exchange? exchange)
    {
        bool failed = exchange?.IsTlsFailure == true;
        TlsFailurePanel.IsVisible = failed;
        PacketCaption.IsVisible = journalLayout && !failed;
        bool handshakeFailed = failed && exchange!.TlsStage == ClientTlsStage.Handshake;
        TlsCertificateSettings.IsVisible = response && journalLayout && handshakeFailed;
        TlsFailureText.Text = "";
        if (failed && exchange != null)
        {
            string stage = handshakeFailed ? "Согласование TLS" : "TLS установлен. Ожидание первого HTTP-запроса";
            TlsFailureText.Text = response
                ? $"{stage} · Клиент → TraceDesk\n{exchange.TlsError}" +
                    (handshakeFailed ? "\n\nПроверьте, доверяет ли клиент сертификату TraceDesk." : "")
                : $"{exchange.JournalStatus} · {exchange.JournalAddress}\n{JournalFormat.FormatTime(exchange.Started)} · {exchange.Source.DisplayName}\nHTTP-запрос не получен.";
        }
        var httpExchange = failed ? null : exchange;
        var packet = response ? httpExchange?.Response : httpExchange?.Request;
        bool webSocket = httpExchange?.IsWebSocket == true;
        apiBodySchema = null;
        jsonBody = null;
        bodyIssue = null;
        BodyTree.Items.Clear();
        TreeStatus.Text = "";
        treeNeedsRefresh = true;
        bodyPending = packet != null && !webSocket;
        jsonContentType = packet is not null && !webSocket && HttpInspectorData.ContentType(packet)
            .Contains("json", StringComparison.OrdinalIgnoreCase);
        UpdatePreviews(httpExchange);
        RefreshTimings();
        var fields = packet?.Headers;
        if (journalLayout)
        {
            CloseHeaderSearch(null, new RoutedEventArgs());
            HeaderRows.SetHeaders(fields);
            HeaderScroll.Offset = default;
        }
        else
        {
            headers.LoadInspectorText(string.Join(newline, (fields ?? []).Select(h => $"{h.Name}: {h.Value}")));
            ResetJsonQueries(httpExchange);
        }
        UpdateHeading();
        if (packet is null)
        {
            body.LoadInspectorText("");
            Parameters.Text = "";
            RefreshTree();
            return;
        }

        if (!response && !webSocket && Uri.TryCreate(packet.Url, UriKind.Absolute, out var url))
            Parameters.Text = string.Join(newline, url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2))
                .Select(parts => $"{WebUtility.UrlDecode(parts[0])} = {WebUtility.UrlDecode(parts.ElementAtOrDefault(1) ?? "")}"));
        else Parameters.Text = "";

        RefreshSelectedBody();
    }

    private void RefreshSelectedBody()
    {
        if (!bodyPending || previewExchange is not { } exchange ||
            (Tabs.SelectedItem != BodyTab && Tabs.SelectedItem != TreeTab && Tabs.SelectedItem != QueryTab)) return;
        bodyPending = false;
        try { LoadBody(exchange); }
        catch (JournalEntryExpiredException)
        {
            bodyIssue = "Запись удалена из журнала.";
            body.LoadInspectorText(bodyIssue);
            RefreshTree();
        }
    }

    private void LoadBody(Exchange exchange)
    {
        var packet = response ? exchange.Response : exchange.Request;
        if (exchange.IsTunnel)
        {
            bodyIssue = "Содержимое скрыто TLS-туннелем.";
            body.LoadInspectorText(bodyIssue);
            RefreshTree();
            return;
        }

        byte[] bytes = packet.Body;
        bool truncated = (response ? exchange.ResponseBytes : exchange.RequestBytes) > bytes.Length;
        bool utf8 = System.Text.Unicode.Utf8.IsValid(bytes);
        string text = utf8 ? Encoding.UTF8.GetString(bytes) : "Base64: " + Convert.ToBase64String(bytes);
        string displayedBody = text;
        if (truncated) bodyIssue = "Тело усечено лимитом журнала.";
        else if (bytes.Length == 0) bodyIssue = "Тело пусто.";
        else if (utf8 && TryReadJson(text.TrimStart('\uFEFF'), out var parsed))
        {
            jsonBody = parsed;
            displayedBody = parsed.ValueKind is JsonValueKind.Object or JsonValueKind.Array
                ? JsonSerializer.Serialize(parsed, prettyJson) : text;
            transformCaption = $"{Caption.Text}  #{exchange.Id}  ·  {exchange.Request.Method}";
            transformUrl = exchange.Request.Url;
        }
        else bodyIssue = "Тело не содержит полного JSON.";

        string warning = truncated ? bodyIssue + newline : "";
        body.LoadInspectorText(warning + displayedBody, jsonBody.HasValue);
        UpdateHeading();
        RefreshTree();
    }

    private static bool TryReadJson(string text, out JsonElement value)
    {
        value = default;
        if (text.AsSpan().TrimStart() is not ['{' or '[' or '"' or '-' or >= '0' and <= '9' or 't' or 'f' or 'n', ..])
            return false;
        try
        {
            using var document = JsonDocument.Parse(text, jsonOptions);
            value = document.RootElement.Clone();
            return true;
        }
        catch (JsonException) { return false; }
    }

    private void AttachEditor(ContentControl host, ToolTextEditor editor, bool json)
    {
        editor.Padding = new Thickness(9, 7);
        editor.UseInspectorSearch();
        host.Content = editor;
        var find = MenuItem("Найти", editor.Find);
        var copy = new MenuItem { Header = "Копировать" };
        copy.Click += async (_, _) =>
        {
            if (editor.SelectionLength > 0 && TopLevel.GetTopLevel(editor)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(editor.SelectedText);
        };
        var menu = new ContextMenu();
        menu.Items.Add(find);
        menu.Items.Add(copy);
        MenuItem? collapse = null, expand = null, transform = null;
        if (json)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(collapse = MenuItem("Свернуть всё", () => editor.FoldAll(true)));
            menu.Items.Add(expand = MenuItem("Развернуть всё", () => editor.FoldAll(false)));
            menu.Items.Add(transform = MenuItem("Преобразовать JSON", () => OpenTransform(null, new RoutedEventArgs())));
            AddBodyApiHint(menu, editor);
        }
        menu.Opening += (_, _) =>
        {
            copy.IsEnabled = editor.SelectionLength > 0;
            if (collapse is not null && expand is not null && transform is not null)
            {
                collapse.IsEnabled = expand.IsEnabled = editor.HasFoldings;
                transform.IsEnabled = jsonBody.HasValue;
            }
        };
        editor.ContextMenu = menu;

        static MenuItem MenuItem(string title, Action run)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => run();
            return item;
        }
    }

    private void UpdateHeading()
    {
        Tabs.IsVisible = !TlsFailurePanel.IsVisible && !directionOnly;
        bool canTransform = jsonBody.HasValue || bodyPending && jsonContentType;
        if (journalLayout)
        {
            bool compact = directionOnly || Bounds.Width is > 0 and < 300;
            Tabs.Classes.Set("compactCaption", compact);
            Caption.IsVisible = !compact;
            AutomationProperties.SetName(Tabs, Caption.Text);
            TransformButton.IsVisible = canTransform;
            return;
        }
        int extra = (QueryTab.IsVisible ? 60 : 0) + (TimingTab.IsVisible ? 75 : 0) + (SocketTab.IsVisible ? 80 : 0) + (ImageTab.IsVisible ? 105 : 0);
        if (Tabs.SelectedItem == TreeTab) extra += 28;
        LegacyCaption.IsVisible = Tabs.SelectedItem != SocketTab && Bounds.Width >= (response ? 286 : 361) + extra;
        TransformButton.IsVisible = canTransform && Bounds.Width >= (response ? 206 : 278) + extra;
    }

    private void RefreshTree()
    {
        if (!treeNeedsRefresh || Tabs.SelectedItem != TreeTab) return;
        treeNeedsRefresh = false;
        TreeStatus.Text = bodyIssue ?? "";
        if (jsonBody is not { } json) return;
        var root = PacketJsonTree.Create("$", json, apiBodySchema);
        BodyTree.Items.Add(root);
        root.IsExpanded = true;
    }

    private void OpenTransform(object? sender, RoutedEventArgs e)
    {
        if (bodyPending && previewExchange is { } entry)
        {
            bodyPending = false;
            try { LoadBody(entry); }
            catch (JournalEntryExpiredException) { return; }
        }
        if (jsonBody is not { } json || TopLevel.GetTopLevel(this) is not Window owner) return;
        _ = JsonToolTransform.Show(owner, JsonSerializer.Serialize(json, prettyJson), allowApply: false,
            caption: transformCaption, url: transformUrl);
    }
}
