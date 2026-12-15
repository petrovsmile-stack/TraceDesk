using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using System.Net;
using System.Text.Json;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private void NewRequest(object? sender, RoutedEventArgs e) => OpenRequestEditor(null);

    private void OpenRequestEditor(Exchange? source) => Run(() =>
    {
        string title = source == null ? "Новый запрос" : $"Изменить и повторить · #{source.Id}";
        string key = source == null ? Guid.NewGuid().ToString() : $"request:{source.Id}";
        if (ActivateWorkspace(key)) return;
        var editor = new RequestEditor(this, session, source);
        AddWorkspace(editor, title, key, editor.Cancel);
    });

    private void ShowSentExchange(Exchange sent)
    {
        RefreshJournal();
        ShowWorkspace(null);
        if (entries.TryGetValue(sent.Id, out var entry) && visibleEntries.Contains(entry))
        {
            Journal.SelectedItem = entry;
            Journal.ScrollIntoView(entry, null);
        }
        else Feedback.Text = $"Запись #{sent.Id} скрыта текущим фильтром или не сохранена в журнале.";
    }

    private async Task RepeatRequest(Exchange entry, bool credentials)
    {
        try
        {
            if (entry.RequestTruncated) { OpenRequestEditor(entry); return; }
            ShowSentExchange(await session.SendAsync(CaptureTools.Replay(entry, credentials), entry.Id));
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private sealed class RequestEditor : Grid
    {
        private readonly CancellationTokenSource lifetime = new();
        internal void Cancel() { lifetime.Cancel(); lifetime.Dispose(); }

        internal RequestEditor(MainWindow owner, TraceSession session, Exchange? source)
        {
            Packet starting = source?.Request.Clone() ?? new Packet();
            bool missingBody = source?.RequestTruncated == true;
            if (missingBody) starting.Body = [];
            var method = Input(starting.Method, "Метод");
            var url = Input(starting.Url, "Полный URL");
            var credentials = new CheckBox { Content = "Сохранить исходные Authorization и Cookie" };
            credentials.IsVisible = source != null;
            var headers = new HeaderEditor(starting.Headers.Where(h => source == null || !CaptureTools.IsCredential(h.Name)));
            var parameters = new HeaderEditor([], "параметра", preserveNames: true);
            List<Header> shownParameters = [];
            bool updatingUrl = false;
            var body = new ToolTextEditor("Тело запроса", editable: true) { Text = starting.Text };
            body.TextChanged += (_, _) => missingBody = false;
            body.UseInspectorSearch();
            var summary = Note();
            var status = Note(missingBody ? "Сохранённое тело усечено. Введите полное тело запроса." : "");
            var output = new PacketInspector();
            output.Configure(true);
            Exchange? result = null;
            object? resultDetails = null;
            var openResult = Button("Открыть запись в журнале", () =>
            {
                if (result != null) owner.ShowSentExchange(result);
                GC.KeepAlive(resultDetails);
            });
            openResult.IsEnabled = false;
            var response = new DockPanel { Children = { summary, openResult, output } };
            DockPanel.SetDock(summary, Dock.Top);
            DockPanel.SetDock(openResult, Dock.Bottom);
            var bodyPanel = new DockPanel();
            var format = Button("Форматировать JSON", () =>
            {
                try { FormatJson(body); } catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); }
            });
            DockPanel.SetDock(format, Dock.Top);
            bodyPanel.Children.Add(format);
            bodyPanel.Children.Add(body);
            var resultTab = Tab("Ответ", response);
            var tabs = new TabControl { Items = { Tab("Заголовки", headers), Tab("Параметры URL", parameters), Tab("Тело", bodyPanel), resultTab } };
            var request = new Grid { ColumnDefinitions = new("100,*"), ColumnSpacing = 6 };
            Add(request, Field("Метод", method), 0);
            Add(request, Field("Полный URL", url), 0, 1);
            var form = new StackPanel { Spacing = 5, Children = { request, credentials } };
            var send = Button("Отправить", () => { }, primary: true);
            var close = Button("Закрыть", () => owner.CloseWorkspace(this));
            RowDefinitions = new("Auto,*,Auto");
            RowSpacing = 8;
            Margin = new Thickness(12);
            Add(this, form, 0);
            Add(this, tabs, 1);
            Add(this, Footer(status, close, send), 2);

            var paste = Button("Вставить cURL…", () => { });
            if (source == null) form.Children.Add(paste);
            paste.Click += async (_, _) =>
            {
                try
                {
                    var command = Input(owner.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() ?? "" : "", "Команда cURL");
                    command.AcceptsReturn = true;
                    command.MinWidth = 550;
                    command.MinHeight = 120;
                    if (!await owner.Dialog("Импорт cURL", command, "Вставить")) return;
                    starting = CurlImport.Parse(command.Text ?? "");
                    method.Text = starting.Method;
                    url.Text = starting.Url;
                    headers.Reset(starting.Headers);
                    body.Text = starting.Text;
                    Message(status, "");
                }
                catch (Exception ex) { Message(status, ErrorText(ex), "Error"); }
            };

            void RefreshParameters()
            {
                if (updatingUrl) return;
                shownParameters = Uri.TryCreate(url.Text, UriKind.Absolute, out var parsed)
                    ? parsed.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(part =>
                    {
                        var pair = part.Split('=', 2);
                        return new Header(WebUtility.UrlDecode(pair[0]), WebUtility.UrlDecode(pair.ElementAtOrDefault(1) ?? ""));
                    }).ToList() : [];
                parameters.Reset(shownParameters);
                bool same = source != null && CaptureTools.SameOrigin(source.Request.Url, url.Text ?? "");
                credentials.IsEnabled = same && starting.Headers.Any(h => CaptureTools.IsCredential(h.Name));
                if (!credentials.IsEnabled) credentials.IsChecked = false;
            }
            // TextChanged runs after updatingUrl is cleared and would cancel the active cell edit.
            url.TextChanging += (_, _) => RefreshParameters();
            parameters.Changed += () =>
            {
                if (updatingUrl || !Uri.TryCreate(url.Text, UriKind.Absolute, out var address)) return;
                try
                {
                    var values = parameters.Values();
                    if (values.SequenceEqual(shownParameters)) return;
                    updatingUrl = true;
                    url.Text = WithQuery(address, values).AbsoluteUri;
                    shownParameters = values;
                }
                catch (ArgumentException) { }
                finally { updatingUrl = false; }
            };
            RefreshParameters();
            send.Click += async (_, _) =>
            {
                send.IsEnabled = false;
                try
                {
                    if (!Uri.TryCreate(url.Text, UriKind.Absolute, out var target) || target.Scheme is not ("http" or "https") || target.UserInfo.Length != 0)
                        throw new ArgumentException("Введите полный HTTP(S) URL без учётных данных.");
                    string verb = (method.Text ?? "").Trim().ToUpperInvariant();
                    if (!TransportWire.IsToken(verb))
                        throw new ArgumentException("Некорректный HTTP-метод.");
                    if (missingBody) throw new ArgumentException("Введите полное тело запроса.");
                    var query = parameters.Read();
                    if (!query.SequenceEqual(shownParameters))
                        target = WithQuery(target, query);
                    else if (Uri.TryCreate(url.Text, UriKind.Absolute, out var currentTarget)) target = currentTarget;
                    var outgoing = headers.Read();
                    foreach (var header in outgoing) TransportWire.ValidateHeader(header);
                    if (source != null && !CaptureTools.SameOrigin(source.Request.Url, target.AbsoluteUri))
                        outgoing.RemoveAll(h => CaptureTools.IsCredential(h.Name) || h.Name.Equals("Host", StringComparison.OrdinalIgnoreCase));
                    else if (credentials.IsChecked == true)
                        outgoing.AddRange(starting.Headers.Where(h => CaptureTools.IsCredential(h.Name) &&
                            !outgoing.Any(existing => existing.Name.Equals(h.Name, StringComparison.OrdinalIgnoreCase))));
                    var payload = EditedBody(body, starting.Body);
                    if (body.Text.Length != 0 && outgoing.Any(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) &&
                        h.Value.Contains("json", StringComparison.OrdinalIgnoreCase))) using (JsonDocument.Parse(body.Text)) { }
                    var packet = new Packet { Url = target.AbsoluteUri, Method = verb, Headers = outgoing, Body = payload };
                    var token = lifetime.Token;
                    Message(status, "Отправляю запрос…");
                    result = await session.SendAsync(packet, source?.Id, token);
                    if (token.IsCancellationRequested) return;
                    resultDetails = result.RetainDetails();
                    summary.Text = $"Запись #{result.Id} · HTTP {result.Response.Status} · {JournalFormat.FormatDuration(result.DurationMs)}";
                    output.Show(result);
                    openResult.IsEnabled = true;
                    tabs.SelectedItem = resultTab;
                    Message(status, "");
                }
                catch (OperationCanceledException) { Message(status, "Запрос отменён."); }
                catch (Exception ex) { Message(status, ErrorText(ex), "Error"); }
                finally { send.IsEnabled = true; }
            };
        }

        private static Uri WithQuery(Uri target, IEnumerable<Header> values) => new UriBuilder(target)
        {
            Query = string.Join("&", values.Select(item => $"{Uri.EscapeDataString(item.Name)}={Uri.EscapeDataString(item.Value)}"))
        }.Uri;
    }
}
