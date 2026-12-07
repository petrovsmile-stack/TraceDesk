using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class BreakpointPauseEditor : Window
{
    internal BreakpointPauseEditor(PendingPause pause, ApiEditorHintContext? apiHints = null)
    {
        Title = "На паузе · " + pause.RuleName;
        Width = 805;
        Height = 630;
        MinWidth = 570;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var original = pause.Message;
        bool response = pause.Stage == "Response";
        var view = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(14) };
        var summary = Note(pause.RequestMethod + "  " + pause.RequestUrl);
        summary.MaxLines = 3;
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        Add(view, summary, 0);
        var method = Input(original.Method, "HTTP-метод");
        method.MinWidth = 82;
        var url = Input(original.Url, "Полный URL");
        var status = Input(original.Status.ToString());
        status.Width = 110;
        status.HorizontalAlignment = HorizontalAlignment.Left;
        var start = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 5 };
        Add(start, method, 0);
        Add(start, url, 0, 1);
        var metadata = new StackPanel { Spacing = 6, Children = { response ? Field("HTTP-статус", status) : Field("Метод и полный URL", start) } };
        Add(view, metadata, 1);

        var headers = new HeaderEditor(original.Headers);
        var body = new ToolTextEditor("Тело обмена", editable: true) { Text = original.Text };
        Control bodyView = body;
        if (apiHints != null)
        {
            var hints = new ApiEditorHints(apiHints, () =>
            {
                int.TryParse(status.Text, out int statusCode);
                return new(response ? pause.RequestMethod : method.Text?.Trim() ?? "",
                    response ? pause.RequestUrl : url.Text?.Trim() ?? "", response, statusCode, ApiHintsText.ContentType(headers.Draft()));
            }, body);
            metadata.Children.Add(hints);
            method.TextChanged += (_, _) => hints.Refresh();
            url.TextChanged += (_, _) => hints.Refresh();
            status.TextChanged += (_, _) => hints.Refresh();
            headers.Changed += hints.Refresh;
            var bodyPanel = new Grid { RowDefinitions = new("Auto,*") };
            hints.ValuesButton.HorizontalAlignment = HorizontalAlignment.Right;
            Add(bodyPanel, hints.ValuesButton, 0);
            Add(bodyPanel, hints.BodyView, 1);
            bodyView = bodyPanel;
        }
        var headerTab = Tab("Заголовки", headers);
        var query = new HeaderEditor(ReadQuery(original.Url));
        var queryTab = Tab("Параметры URL", query);
        var bodyTab = Tab("Тело", bodyView);
        var tabs = new TabControl
        {
            ItemsSource = response ? new[] { headerTab, bodyTab } : new[] { headerTab, queryTab, bodyTab },
            SelectedIndex = response ? 1 : 0
        };
        Add(view, tabs, 2);
        var loadedParameters = ReadQuery(original.Url);
        bool updatingUrl = false;
        void SetQuery()
        {
            var parameters = query.Read();
            if (parameters.SequenceEqual(loadedParameters) || !Uri.TryCreate(url.Text, UriKind.Absolute, out var address)) return;
            updatingUrl = true;
            try
            {
                url.Text = new UriBuilder(address)
                {
                    Query = string.Join("&", parameters.Select(value => Uri.EscapeDataString(value.Name) + "=" +
                        Uri.EscapeDataString(value.Value)))
                }.Uri.AbsoluteUri;
                loadedParameters = parameters;
            }
            finally { updatingUrl = false; }
        }
        if (!response)
        {
            url.TextChanged += (_, _) =>
            {
                if (updatingUrl) return;
                loadedParameters = ReadQuery(url.Text ?? "");
                query.Reset(loadedParameters);
            };
        }
        var feedback = Note();
        var cancel = Button("× Отменить обмен", () => { pause.Cancel(); Close(); });
        var resume = Button("Продолжить", () =>
        {
            try
            {
                var edited = original.Clone();
                if (response)
                {
                    if (!int.TryParse(status.Text, out int code)) throw new ArgumentException("Введите HTTP-статус от 200 до 599.");
                    edited.Status = code;
                }
                else
                {
                    SetQuery();
                    edited.Method = method.Text?.Trim().ToUpperInvariant() ?? "";
                    edited.Url = url.Text?.Trim() ?? "";
                }
                edited.Headers = headers.Read();
                edited.Body = EditedBody(body, original.Body);
                if (!edited.Body.AsSpan().SequenceEqual(original.Body) && edited.Body.Length != 0 &&
                    edited.Headers.Any(header => header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) &&
                        header.Value.Contains("json", StringComparison.OrdinalIgnoreCase)))
                {
                    try { using var json = JsonDocument.Parse(body.Text); }
                    catch (JsonException) { tabs.SelectedItem = bodyTab; body.Focus(); throw; }
                }
                pause.Continue(Unchanged(edited, original) ? null : edited);
                Close();
            }
            catch (Exception ex) when (IsEditableError(ex)) { Message(feedback, ErrorText(ex), "Error"); }
        }, primary: true);
        Add(view, Footer(feedback, cancel, resume), 3);
        Content = view;
    }

    private static bool Unchanged(Packet left, Packet right) =>
        left.Method == right.Method && left.Url == right.Url && left.Status == right.Status &&
        left.Headers.SequenceEqual(right.Headers) && left.Body.AsSpan().SequenceEqual(right.Body);

    private static List<Header> ReadQuery(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address)) return [];
        return address.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(value =>
        {
            string[] parts = value.Split('=', 2);
            return new Header(WebUtility.UrlDecode(parts[0]), parts.Length == 1 ? "" : WebUtility.UrlDecode(parts[1]));
        }).ToList();
    }
}
