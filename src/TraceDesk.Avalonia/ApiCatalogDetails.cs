using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ApiCatalogWindow
{
    private sealed record FieldRow(string Path, string Source, string Type, string Required, string Enum, string Description);

    private static Control ApiDetails(ApiCatalogApi api)
    {
        var pane = new StackPanel { Spacing = 6, Children = { Heading(api.Name) } };
        if (api.Environment != null) pane.Children.Add(Note($"Окружение: {api.Environment}"));
        if (api.Version != null) pane.Children.Add(Note($"Версия API: {api.Version}"));
        if (api.Host != null) pane.Children.Add(Note($"Адрес: {api.Host}"));
        foreach (var server in api.Servers)
        {
            pane.Children.Add(Note(server.Description == null ? server.Url : $"{server.Url} · {server.Description}"));
            foreach (var (key, value) in server.Variables)
            {
                string text = $"{{{key}}} = {value.Default}";
                if (value.Values.Length > 0) text += " · " + string.Join(", ", value.Values);
                if (value.Description != null) text += " · " + value.Description;
                pane.Children.Add(Note(text));
            }
        }
        return pane;
    }

    private Control MethodDetails(ApiCatalogDocument document, ApiCatalogMethod method)
    {
        var title = Heading(method.Name);
        var command = new SelectableTextBlock { Text = method.Signature, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        var exportMethod = Button("Экспорт метода…", null, icon: "Export");
        exportMethod.HorizontalAlignment = HorizontalAlignment.Left;
        exportMethod.Click += async (_, _) => await RunBusy(() => Export([new(document, method)]));
        var pane = new StackPanel { Spacing = 8, Focusable = true, Children = { title, command } };
        if (method.Description != null) pane.Children.Add(new SelectableTextBlock { Text = method.Description, TextWrapping = TextWrapping.Wrap });
        if (method.Version != null) pane.Children.Add(Note($"Версия метода: {method.Version}"));
        pane.Children.Add(ApiDetails(document.Api));
        pane.Children.Add(exportMethod);
        var sections = new TabControl { Items = { Tab("Входы", Inputs(method)), Tab("Ответы", Responses(method)) }, SelectedIndex = 0 };
        pane.Children.Add(sections);
        return pane;
    }

    private static Control Inputs(ApiCatalogMethod method)
    {
        var pane = new StackPanel { Spacing = 8, Margin = new Thickness(0, 7, 0, 0) };
        if (method.Parameters.Length > 0)
        {
            var rows = new List<FieldRow>();
            foreach (var parameter in method.Parameters)
                AppendFields(rows, parameter.Schema, PropertyPath("", parameter.Name), parameter.Location, parameter.Required, parameter.Description);
            pane.Children.Add(Heading("Параметры"));
            pane.Children.Add(FieldGrid(rows, "Параметры запроса"));
        }
        if (method.RequestBody is { } body)
        {
            pane.Children.Add(Heading(body.Required ? "Тело запроса · обязательное" : "Тело запроса · необязательное"));
            if (body.Description != null) pane.Children.Add(Note(body.Description));
            pane.Children.Add(ContentDetails(body.Content, "Формат тела запроса", "тело"));
        }
        if (pane.Children.Count == 0) pane.Children.Add(Note("Входные параметры и тело запроса не описаны."));
        return pane;
    }

    private static Control Responses(ApiCatalogMethod method)
    {
        if (method.Responses.Length == 0) return Note("Ответы не описаны.");
        var status = new ComboBox { ItemsSource = method.Responses.Select(response => response.Code).ToArray() };
        var content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        status.SelectionChanged += (_, _) =>
        {
            if (status.SelectedIndex < 0) return;
            var selected = method.Responses[status.SelectedIndex];
            var panel = new StackPanel { Spacing = 7 };
            if (selected.Description != null) panel.Children.Add(Note(selected.Description));
            panel.Children.Add(ContentDetails(selected.Content, "Формат ответа", "ответ"));
            content.Content = panel;
        };
        status.SelectedIndex = 0;
        return new StackPanel { Spacing = 8, Margin = new Thickness(0, 7, 0, 0), Children = { Field("Статус ответа", status), content } };
    }

    private static Control ContentDetails(Dictionary<string, ApiCatalogSchema?> media, string label, string source)
    {
        if (media.Count == 0) return Note("Схема тела не указана.");
        var values = media.ToArray();
        var content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Control SchemaView(int index)
        {
            if (values[index].Value is not { } schema) return Note("Схема тела не указана.");
            var rows = new List<FieldRow>();
            AppendFields(rows, schema, "", source, null);
            return rows.Count == 0 ? Note("В схеме нет описанных полей.") : FieldGrid(rows, label);
        }
        var panel = new StackPanel { Spacing = 7 };
        if (values.Length > 1)
        {
            var choice = new ComboBox { ItemsSource = values.Select(pair => pair.Key).ToArray(), SelectedIndex = 0 };
            choice.SelectionChanged += (_, _) => { if (choice.SelectedIndex >= 0) content.Content = SchemaView(choice.SelectedIndex); };
            panel.Children.Add(Field(label, choice));
        }
        else panel.Children.Add(Note(values[0].Key));
        content.Content = SchemaView(0);
        panel.Children.Add(content);
        return panel;
    }

    private static Control FieldGrid(List<FieldRow> rows, string label)
    {
        var grid = new DataGrid
        {
            ItemsSource = rows, AutoGenerateColumns = false, IsReadOnly = true, MaxHeight = 260, MinHeight = 72,
            CanUserReorderColumns = false, CanUserResizeColumns = false
        };
        AutomationProperties.SetName(grid, label);
        grid.Columns.Add(Column("Поле", row => row.Path, 2));
        grid.Columns.Add(Column("Откуда", row => row.Source, 1));
        grid.Columns.Add(Column("Тип", row => row.Type, 1.4));
        grid.Columns.Add(Column("Обязат.", row => row.Required, 1));
        var path = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        var description = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        var allowed = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(allowed, "Допустимые значения поля");
        var details = new StackPanel { Spacing = 3, Children = { path, description, allowed } };
        grid.SelectionChanged += (_, _) =>
        {
            var field = grid.SelectedItem as FieldRow;
            details.IsVisible = field != null;
            path.Text = field?.Path;
            description.IsVisible = !string.IsNullOrEmpty(field?.Description);
            description.Text = field?.Description;
            allowed.IsVisible = !string.IsNullOrEmpty(field?.Enum);
            allowed.Text = allowed.IsVisible ? $"Допустимые значения: {field!.Enum}" : null;
        };
        grid.SelectedIndex = 0;
        return new StackPanel { Spacing = 6, Children = { grid, details } };

        static DataGridTemplateColumn Column(string header, Func<FieldRow, string> get, double width) => new()
        {
            Header = header, Width = new DataGridLength(width, DataGridLengthUnitType.Star),
            CellTemplate = new FuncDataTemplate<FieldRow>((row, _) =>
            {
                string text = row == null ? "" : get(row);
                var cell = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5, 3) };
                ToolTip.SetTip(cell, text.Length == 0 ? null : text);
                return cell;
            })
        };
    }

    private static void AppendFields(List<FieldRow> rows, ApiCatalogSchema? schema, string path, string source, bool? required, string? description = null)
    {
        string type = schema switch
        {
            { Types.Length: > 0 } => string.Join(" | ", schema.Types),
            { Fields.Count: > 0 } => "object",
            { Items: not null } => "array",
            _ => "—"
        };
        if (schema?.Format is { } format) type += $" ({format})";
        if (path.Length > 0 || schema?.Fields.Count is null or 0 || schema.Description != null || schema.Values.Length > 0)
            rows.Add(new(path.Length > 0 ? path : "$", source, type, required switch { true => "Да", false => "Нет", null => "—" },
                schema == null ? "" : string.Join(", ", schema.Values.Select(value => value.GetRawText())),
                description ?? schema?.Description ?? ""));
        if (schema == null) return;
        foreach (var (name, field) in schema.Fields)
            AppendFields(rows, field, PropertyPath(path, name), source, schema.Required.Contains(name, StringComparer.Ordinal));
        if (schema.Items != null) AppendFields(rows, schema.Items, (path.Length == 0 ? "$" : path) + "[]", source, null);
    }

    internal static string PropertyPath(string prefix, string name)
    {
        if (name.Length == 0 || name.Any(ch => !char.IsLetterOrDigit(ch) && ch is not '_' and not '-'))
            return prefix + "[" + JsonSerializer.Serialize(name) + "]";
        return prefix.Length == 0 ? name : prefix + "." + name;
    }
}
