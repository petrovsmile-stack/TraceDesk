using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class ToolScriptPreview
{
    private sealed record MessageView(TextBox StartLine, TextBox Type, ToolTextEditor Source, ToolTextEditor Result, TextBlock Metadata);

    internal static async Task Show(Window owner, ScriptRule rule, Exchange? source = null)
    {
        var (originalRequest, originalResponse, description) = source == null
            ? Sample(rule) : await Task.Run(() => Capture(source));
        var dialog = new Window
        {
            Title = "Пробный запуск скрипта", Width = 950, Height = 620, MinWidth = 680, MinHeight = 430,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var status = Note();
        var (requestTab, request) = AddMessage("Запрос", "HTTP-метод", originalRequest.Method, originalRequest.Text, status);
        var (responseTab, response) = AddMessage("Ответ", "HTTP-статус", originalResponse.Status.ToString(), originalResponse.Text, status);
        request.Type.Text = ContentType(originalRequest);
        response.Type.Text = ContentType(originalResponse);
        var console = new ToolTextEditor("Консоль пробного запуска", editable: false, language: "") { WordWrap = true };
        var tabs = new TabControl
        {
            ItemsSource = new[] { requestTab, responseTab, Tab("Консоль", console) },
            SelectedIndex = rule.Format == ScriptRule.ProxymanFormat || string.IsNullOrWhiteSpace(rule.RequestCode) ? 1 : 0
        };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        Add(root, Note(description + " · выполняется локально, без отправки запроса."), 0);
        Add(root, tabs, 1);
        var run = Button("Выполнить", () => { }, primary: true);
        Add(root, Footer(status, Button("Закрыть", dialog.Close), run), 2);
        dialog.Content = root;
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        dialog.Closed += (_, _) => cancellation.Cancel();
        run.Click += async (_, _) =>
        {
            run.IsEnabled = false;
            try
            {
                if (!int.TryParse(response.StartLine.Text, out int httpStatus) || httpStatus is < 200 or > 599)
                {
                    tabs.SelectedIndex = 1;
                    response.StartLine.Focus();
                    throw new ArgumentException("Введите HTTP-статус от 200 до 599.");
                }
                var testRequest = Edited(originalRequest, request);
                testRequest.Method = new HttpMethod(request.StartLine.Text?.Trim() ?? "").Method;
                var testResponse = Edited(originalResponse, response);
                testResponse.Status = httpStatus;
                request.Result.Text = response.Result.Text = console.Text = "";
                request.Metadata.Text = response.Metadata.Text = "";
                Message(status, "Выполняется…");
                var result = await Task.Run(() => RuleEngine.PreviewScriptAsync(rule, testRequest, testResponse, token), token);
                token.ThrowIfCancellationRequested();
                ShowResult(request, result.Request, result.Request.Method + " " + result.Request.Url);
                ShowResult(response, result.Response, result.Response.Status.ToString());
                console.Text = string.Join(Environment.NewLine, result.Log);
                Message(status, "Пробный запуск завершён.", "SocketOutgoing");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); }
            finally { if (!token.IsCancellationRequested) run.IsEnabled = true; }
        };
        await WindowChrome.ShowDialog(dialog, owner, "Script");
    }

    private static (Packet, Packet, string) Sample(ScriptRule rule) =>
        (new Packet { Url = TraceSession.SampleUrl, Method = rule.Method == "ANY" ? "POST" : rule.Method,
             Headers = [new("Content-Type", "application/json")], Text = """{"limit": 2}""" },
         new Packet { Status = 200, Headers = [new("Content-Type", "application/json")], Text = """
             [
               { "id": 1, "name": "Тестовый товар", "available": true },
               { "id": 2, "name": "Другой товар", "available": false }
             ]
             """ }, $"Тестовый обмен · {TraceSession.SampleUrl}");

    internal static (Packet Request, Packet Response, string Description) Capture(Exchange source)
    {
        var lease = source.RetainDetails();
        try
        {
            var request = source.Request.Copy(TraceSession.BodyLimit);
            var response = source.Response.Copy(TraceSession.BodyLimit);
            string description = $"Запись №{source.Id} · {request.Url}";
            if (source.RequestTruncated || source.ResponseTruncated ||
                request.Body.LongLength < source.RequestBytes || response.Body.LongLength < source.ResponseBytes)
                description += " · тело показано частично";
            return (request, response, description);
        }
        finally { GC.KeepAlive(lease); }
    }

    private static string ContentType(Packet packet) =>
        packet.Headers.FirstOrDefault(header => header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value ?? "";

    private static Packet Edited(Packet original, MessageView view)
    {
        var copy = original.Clone();
        if (view.Source.Text != original.Text) copy.Text = view.Source.Text;
        string type = view.Type.Text?.Trim() ?? "";
        if (type != ContentType(original))
        {
            copy.Headers.RemoveAll(header => header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase));
            if (type.Length > 0) copy.Headers.Add(new("Content-Type", type));
        }
        return copy;
    }

    private static void ShowResult(MessageView view, Packet packet, string startLine)
    {
        view.Result.Text = packet.Text;
        view.Metadata.Text = startLine;
        ToolTip.SetTip(view.Metadata, startLine + Environment.NewLine +
            string.Join(Environment.NewLine, packet.Headers.Select(header => header.Name + ": " + header.Value)));
        try { FormatJson(view.Result, focus: false); }
        catch (System.Text.Json.JsonException) { }
    }

    private static (TabItem, MessageView) AddMessage(string title, string startLabel, string start, string initial, TextBlock status)
    {
        var entry = Input(start);
        entry.MinWidth = 78;
        var type = Input("application/json");
        var inputFields = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        Add(inputFields, Field(startLabel, entry), 0);
        Add(inputFields, Field("Content-Type", type), 0, 1);
        var source = new ToolTextEditor(title + " · исходное тело", editable: true) { Text = initial };
        var output = new ToolTextEditor(title + " · результат", editable: false);
        var sourcePane = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 5 };
        Add(sourcePane, inputFields, 0);
        Add(sourcePane, BodyBar("Исходное тело", source, status), 1);
        Add(sourcePane, source, 2);
        var metadata = Note();
        var outputPane = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 5 };
        Add(outputPane, BodyBar("Результат", output, status), 0);
        Add(outputPane, metadata, 1);
        Add(outputPane, output, 2);
        var pair = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8, Margin = new Thickness(0, 7) };
        Add(pair, sourcePane, 0);
        Add(pair, outputPane, 0, 1);
        return (Tab(title, pair), new(entry, type, source, output, metadata));
    }

    private static Control BodyBar(string label, ToolTextEditor editor, TextBlock status) => Row(Label(label),
        Button("⌕", editor.Find), Button("Форматировать JSON", () =>
        {
            try { FormatJson(editor); }
            catch (System.Text.Json.JsonException ex) { Message(status, ErrorText(ex), "Error"); }
        }));
}
