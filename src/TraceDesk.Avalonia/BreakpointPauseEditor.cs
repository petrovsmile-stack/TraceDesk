using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class BreakpointPauseEditor : Grid
{
    private readonly Func<Packet?> readDraft;
    private readonly TextBlock feedback = Note();

    internal BreakpointPauseEditor(PendingPause pause, ApiEditorHintContext? apiHints = null)
    {
        var original = pause.Message;
        bool response = pause.Stage == "Response";
        RowDefinitions = new("Auto,Auto,*,Auto");
        RowSpacing = 8;
        var title = Label((response ? "Ответ" : "Запрос") + " · " + pause.RuleName);
        title.FontWeight = FontWeight.SemiBold;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(title, pause.RuleName);
        Add(this, title, 0);
        var method = Input(original.Method, "HTTP-метод");
        method.Width = 96;
        var url = Input(original.Url, "Полный URL");
        var status = Input(original.Status.ToString());
        status.Width = 110;
        status.HorizontalAlignment = HorizontalAlignment.Left;
        var start = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 5 };
        Add(start, method, 0);
        Add(start, url, 0, 1);
        var metadata = new StackPanel { Spacing = 6 };
        if (response)
        {
            var summary = Note(pause.RequestMethod + "  " + pause.RequestUrl);
            summary.MaxLines = 2;
            summary.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(summary, summary.Text);
            metadata.Children.Add(summary);
        }
        metadata.Children.Add(response ? Field("HTTP-статус", status) : Field("Метод и полный URL", start));
        Add(this, metadata, 1);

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
        var loadedParameters = ReadQuery(original.Url);
        var query = new HeaderEditor(loadedParameters, "параметра", preserveNames: true);
        var queryTab = Tab("Параметры URL", query);
        var bodyTab = Tab("Тело", bodyView);
        var tabs = new TabControl
        {
            ItemsSource = response ? new[] { headerTab, bodyTab } : new[] { headerTab, queryTab, bodyTab },
            SelectedIndex = response ? 1 : 0
        };
        Add(this, tabs, 2);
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
        Add(this, feedback, 3);
        readDraft = () =>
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
            if (Unchanged(edited, original)) return null;
            if (!edited.Body.AsSpan().SequenceEqual(original.Body) && edited.Body.Length != 0 &&
                edited.Headers.Any(header => header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) &&
                    header.Value.Contains("json", StringComparison.OrdinalIgnoreCase)))
            {
                try { using var json = JsonDocument.Parse(body.Text); }
                catch (JsonException) { tabs.SelectedItem = bodyTab; body.Focus(); throw; }
            }
            MessageEdits.Validate(edited, original, pause.Stage);
            return edited;
        };
    }

    internal bool TryPrepare(out Packet? changes)
    {
        try
        {
            feedback.Text = "";
            changes = readDraft();
            return true;
        }
        catch (Exception ex) when (IsEditableError(ex))
        {
            Message(feedback, ErrorText(ex), "Error");
            changes = null;
            return false;
        }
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
