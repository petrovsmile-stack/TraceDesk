using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed record ApiEditorHintContext(Func<Task<ApiCatalogStore>> Load, Action<Control> OpenCatalog)
{
    internal event Action? Changed;
    internal void NotifyChanged() => Changed?.Invoke();
}
internal sealed record ApiHintRequest(string Method, string Url, bool Response, int Status, string? ContentType);

internal static class ApiHintsText
{
    internal static string? ContentType(IEnumerable<Header> headers) =>
        headers.FirstOrDefault(header => header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value;

    internal static string? Warning(ApiCatalogMatch match) => match.Kind switch
    {
        ApiCatalogMatchKind.Missing => $"Для {match.Signature} нет описания API.",
        ApiCatalogMatchKind.Ambiguous => $"Найдено несколько описаний API для {match.Signature}.",
        _ => null
    };

    internal static string? Field(ApiCatalogSchema schema, string? description = null, bool? required = null)
    {
        var lines = new List<string>();
        if ((description ?? schema.Description) is { } text) lines.Add(text);
        if (schema.Types.Length > 0) lines.Add("Тип: " + string.Join(" | ", schema.Types) + (schema.Format == null ? "" : $" ({schema.Format})"));
        if (required != null) lines.Add(required == true ? "Обязательное поле" : "Необязательное поле");
        if (schema.Values.Length > 0)
            lines.Add("Допустимые значения: " + string.Join(", ", schema.Values.Select(value => value.GetRawText())));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }
}

internal sealed class ApiEditorHints : ContentControl
{
    private sealed record Hint(string Name, string Details);
    private readonly ApiEditorHintContext context;
    private readonly Func<ApiHintRequest> read;
    private readonly ToolTextEditor body;
    private readonly Func<bool>? hasFullBody;
    private readonly ContentControl detail = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Border card;
    private readonly DispatcherTimer caretTimer = new() { Interval = TimeSpan.FromMilliseconds(75) };
    private ApiCatalogStore? store;
    private bool loading;
    private ApiHintRequest? shown;
    private ApiCatalogSchema? schema;
    private ApiJsonField.Lookup? fieldLookup;
    private string? version;
    private string? warning;
    private ApiJsonField? displayedField;
    private string? displayedText;
    private string? displayedNotice;
    private (string Text, int Offset)? lastInsertion;

    internal ApiEditorHints(ApiEditorHintContext context, Func<ApiHintRequest> read, ToolTextEditor body,
        Func<bool>? hasFullBody = null)
    {
        this.context = context;
        this.read = read;
        this.body = body;
        this.hasFullBody = hasFullBody;
        ValuesButton = new ToggleButton { Classes = { "tool" }, Width = 28, MinHeight = 27,
            Padding = new Thickness(4), HorizontalContentAlignment = HorizontalAlignment.Center, IsChecked = false,
            Content = new IconGlyph { Kind = "Info", Width = 14, Height = 14 } };
        AutomationProperties.SetName(ValuesButton, "Подсказки API");
        ToolTip.SetTip(ValuesButton, "Подсказки API");
        card = Panel(new ScrollViewer { Content = detail }, "SurfaceAlt");
        card.IsVisible = false;
        BodyView = new Grid();
        Add(BodyView, body, 0);
        Add(BodyView, card, 0, 1);
        BodyView.SizeChanged += (_, _) => LayoutCard();
        ValuesButton.IsCheckedChanged += (_, _) =>
        {
            if (ValuesButton.IsChecked == true) FollowCaret();
            else { caretTimer.Stop(); HideCard(); }
        };
        caretTimer.Tick += (_, _) =>
        {
            caretTimer.Stop();
            FollowCaret();
        };
        body.TextArea.Caret.PositionChanged += (_, _) => QueueCaretUpdate();
        BodyView.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !card.IsVisible) return;
            CloseCard();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        body.TextChanged += (_, _) =>
        {
            lastInsertion = null;
            fieldLookup = null;
            if (ValuesButton.IsChecked == true) QueueCaretUpdate();
            else HideCard();
        };
        AttachMenu();
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AttachedToVisualTree += (_, _) =>
        {
            context.Changed += RefreshContext;
            RefreshContext();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            context.Changed -= RefreshContext;
            caretTimer.Stop();
        };
    }

    internal ToggleButton ValuesButton { get; }
    internal Grid BodyView { get; }

    private async void RefreshContext()
    {
        shown = null;
        if (store == null) await Load();
        else Refresh();
    }

    private async Task Load()
    {
        if (loading || store != null) return;
        loading = true;
        try { store = await context.Load(); Refresh(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { SetSchema(null, null, $"Не удалось загрузить описания API. {ex.Message}"); }
        finally { loading = false; }
    }

    internal void Refresh()
    {
        if (store == null) return;
        var request = read();
        if (request == shown) return;
        shown = request;
        var match = ApiCatalogMatcher.Find(store.Documents, request.Method, request.Url);
        var bodySchema = request.Response && request.Status is < 100 or >= 600 ? null :
            ApiCatalogMatcher.Body(match.Method, request.Response, request.Status, request.ContentType);
        SetSchema(bodySchema, match.Method?.Version, ApiHintsText.Warning(match));
        var fields = new List<Hint>();
        if (match.Method is { } method && !request.Response)
            foreach (var parameter in method.Parameters)
            {
                string path = ApiCatalogWindow.PropertyPath("", parameter.Name);
                if (parameter.Schema == null)
                {
                    if (parameter.Description != null) fields.Add(new($"{parameter.Location} · {path}", parameter.Description));
                }
                else AddField(parameter.Schema, parameter.Location, path, parameter.Required, parameter.Description);
            }
        if (fields.Count == 0) { Content = null; return; }
        var choice = new ComboBox { ItemsSource = fields.Select(field => field.Name).ToArray(), SelectedIndex = 0 };
        var details = new SelectableTextBlock { Text = fields[0].Details, TextWrapping = TextWrapping.Wrap, MaxLines = 4 };
        ToolTip.SetTip(details, details.Text);
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedIndex < 0) return;
            details.Text = fields[choice.SelectedIndex].Details;
            ToolTip.SetTip(details, details.Text);
        };
        var content = new StackPanel { Spacing = 4, Children = { Field("Поле API", choice), details } };
        var expander = new Expander { Header = "Параметры API", Content = content, IsExpanded = false };
        AutomationProperties.SetName(expander, "Параметры API");
        Content = expander;

        void AddField(ApiCatalogSchema schema, string source, string path, bool? required, string? description = null)
        {
            if (ApiHintsText.Field(schema, description, required) is { } detailsText)
                fields.Add(new($"{source} · {(path.Length == 0 ? "$" : path)}", detailsText));
            foreach (var (name, field) in schema.Fields)
                AddField(field, source, ApiCatalogWindow.PropertyPath(path, name), schema.Required.Contains(name, StringComparer.Ordinal));
            if (schema.Items != null) AddField(schema.Items, source, (path.Length == 0 ? "$" : path) + "[]", null);
        }
    }

    private void SetSchema(ApiCatalogSchema? value, string? methodVersion, string? notice)
    {
        schema = value;
        version = methodVersion;
        warning = notice;
        lastInsertion = null;
        ToolTip.SetTip(ValuesButton, notice == null ? "Подсказки API" : $"Подсказки API\n{notice}");
        AutomationProperties.SetHelpText(ValuesButton, notice ?? "");
        displayedField = null;
        displayedNotice = null;
        if (ValuesButton.IsChecked == true) FollowCaret();
        else HideCard();
    }

    private void AttachMenu()
    {
        var command = new MenuItem { Header = "Описание поля API" };
        var menu = new ContextMenu { Items = { command } };
        body.ContextMenu = menu;
        int? pointer = null;
        ApiJsonField? selected = null;
        string? selectedSnapshot = null;
        ApiCatalogSchema? selectedSchema = null;
        body.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            var view = body.TextArea.TextView;
            if (!e.TryGetPosition(view, out var point)) return;
            var position = new Rect(view.Bounds.Size).Contains(point)
                ? view.GetPositionFloor(point + view.ScrollOffset) : null;
            pointer = position is { } location ? body.Document.GetOffset(location.Location) : -1;
        }, RoutingStrategies.Tunnel);
        body.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (schema == null || e.Key != Key.F10 || e.KeyModifiers != KeyModifiers.Shift) return;
            menu.Open(body);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        menu.Opening += (_, e) =>
        {
            selected = FindField(pointer ?? body.CaretOffset, allowLeft: true);
            selectedSnapshot = selected == null ? null : body.Text;
            selectedSchema = schema;
            pointer = null;
            e.Cancel = selected == null;
        };
        command.Click += (_, _) =>
        {
            if (selected is { } field && selectedSnapshot == body.Text && ReferenceEquals(schema, selectedSchema))
            {
                if (ValuesButton.IsChecked == true) body.CaretOffset = field.ValueOffset;
                caretTimer.Stop();
                ShowField(field);
            }
        };
    }

    private ApiJsonField? FindField(int offset, bool allowLeft = false)
    {
        if (schema == null || hasFullBody?.Invoke() == false) return null;
        var lookup = fieldLookup ??= new ApiJsonField.Lookup(body.Text);
        var exact = lookup.Find(offset, schema);
        if (!allowLeft || exact?.ValueLength > 0) return exact;
        var left = lookup.Find(offset - 1, schema);
        return left is { ValueLength: > 0 } && left.ValueOffset + left.ValueLength == offset ? left : exact ?? left;
    }

    private void QueueCaretUpdate()
    {
        if (ValuesButton.IsChecked != true) return;
        caretTimer.Stop();
        caretTimer.Start();
    }

    private void FollowCaret()
    {
        if (ValuesButton.IsChecked != true) return;
        if (FindField(body.CaretOffset, allowLeft: true) is { } field) { ShowField(field); return; }
        string notice = warning ?? (store == null ? "Загрузка описаний API…" : schema == null
            ? "Для текущего обмена нет описания тела API."
            : "Поставьте курсор на имя или значение описанного поля в полном JSON-теле.");
        if (card.IsVisible && displayedNotice == notice) return;
        displayedField = null;
        displayedText = null;
        displayedNotice = notice;
        var message = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
        Add(message, Note(notice), 0);
        Add(message, Button("Закрыть", CloseCard), 0, 1);
        detail.Content = warning == null ? message : new StackPanel { Spacing = 6, Children =
        {
            message, Button("Описание API…", () => context.OpenCatalog(this))
        }};
        ShowCard();
    }

    private void ShowField(ApiJsonField field)
    {
        if (schema == null || shown == null || hasFullBody?.Invoke() == false) return;
        string snapshot = body.Text;
        if (card.IsVisible && field == displayedField && snapshot == displayedText) return;
        displayedField = field;
        displayedText = snapshot;
        displayedNotice = null;
        string? value = field.ValueLength > 0 ? snapshot.Substring(field.ValueOffset, field.ValueLength) : null;
        detail.Content = ApiEditorHintCard.Create(field, value, shown, version, CloseCard, Replace,
            lastInsertion == (snapshot, field.ValueOffset) ? Undo : null);
        ShowCard();

        bool IsCurrent() => card.IsVisible && displayedField == field && snapshot == body.Text &&
            (ValuesButton.IsChecked != true || FindField(body.CaretOffset, allowLeft: true) == field);

        void Replace(string replacement)
        {
            if (value == null || !IsCurrent()) return;
            if (value != replacement)
            {
                body.Document.Replace(field.ValueOffset, field.ValueLength, replacement);
                lastInsertion = (body.Text, field.ValueOffset);
            }
            body.CaretOffset = field.ValueOffset;
            if (FindField(field.ValueOffset) is { } updated) ShowField(updated);
            body.TextArea.Focus();
        }

        void Undo()
        {
            if (lastInsertion != (snapshot, field.ValueOffset) || !IsCurrent()) return;
            body.Document.UndoStack.Undo();
            body.CaretOffset = field.ValueOffset;
            if (FindField(field.ValueOffset) is { } updated) ShowField(updated);
            body.TextArea.Focus();
        }
    }

    private void ShowCard()
    {
        card.IsVisible = true;
        LayoutCard();
    }

    private void HideCard()
    {
        if (!card.IsVisible) return;
        card.IsVisible = false;
        detail.Content = null;
        displayedField = null;
        displayedText = null;
        displayedNotice = null;
        LayoutCard();
    }

    private void CloseCard()
    {
        ValuesButton.IsChecked = false;
        HideCard();
        body.TextArea.Focus();
    }

    private void LayoutCard()
    {
        bool sideBySide = card.IsVisible && BodyView.Bounds.Width >= 700;
        BodyView.ColumnDefinitions = new(sideBySide ? "3*,2*" : "*");
        BodyView.RowDefinitions = new(card.IsVisible && !sideBySide ? "*,Auto" : "*");
        BodyView.ColumnSpacing = sideBySide ? 8 : 0;
        BodyView.RowSpacing = card.IsVisible && !sideBySide ? 6 : 0;
        Grid.SetColumn(card, sideBySide ? 1 : 0);
        Grid.SetRow(card, sideBySide || !card.IsVisible ? 0 : 1);
        card.MaxHeight = sideBySide ? double.PositiveInfinity : Math.Clamp(BodyView.Bounds.Height * .55, 96, 235);
    }
}
