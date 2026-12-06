using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed record ApiEditorHintContext(Func<Task<ApiCatalogStore>> Load, Action<Control> OpenCatalog, Func<bool>? Enabled = null)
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
    private ApiCatalogStore? store;
    private bool loading;
    private ApiHintRequest? shown;

    internal ApiEditorHints(ApiEditorHintContext context, Func<ApiHintRequest> read)
    {
        this.context = context;
        this.read = read;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AttachedToVisualTree += (_, _) =>
        {
            context.Changed += RefreshContext;
            RefreshContext();
        };
        DetachedFromVisualTree += (_, _) => context.Changed -= RefreshContext;
    }

    private async void RefreshContext()
    {
        shown = null;
        if (context.Enabled?.Invoke() == false) { Content = null; return; }
        if (store == null) await Load();
        else Refresh();
    }

    private async Task Load()
    {
        if (loading || store != null) return;
        loading = true;
        try { store = await context.Load(); Refresh(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { if (context.Enabled?.Invoke() != false) Content = Note($"Не удалось загрузить описания API. {ex.Message}"); }
        finally { loading = false; }
    }

    internal void Refresh()
    {
        if (store == null || context.Enabled?.Invoke() == false) return;
        var request = read();
        if (request == shown) return;
        shown = request;
        var match = ApiCatalogMatcher.Find(store.Documents, request.Method, request.Url);
        if (ApiHintsText.Warning(match) is { } message)
        {
            var warning = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
            Add(warning, Note(message), 0);
            Add(warning, Button("Описание API…", () => context.OpenCatalog(this)), 0, 1);
            Content = warning;
            return;
        }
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
        if ((!request.Response || request.Status is >= 100 and < 600) &&
            ApiCatalogMatcher.Body(match.Method, request.Response, request.Status, request.ContentType) is { } body)
            AddField(body, "тело", "", null);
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
        var expander = new Expander { Header = $"Поля API · {match.Signature}", Content = content, IsExpanded = false };
        AutomationProperties.SetName(expander, "Поля API");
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
}
