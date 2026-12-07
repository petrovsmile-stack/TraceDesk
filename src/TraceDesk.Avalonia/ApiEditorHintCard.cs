using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal static class ApiEditorHintCard
{
    internal static Control Create(ApiJsonField field, string? value, ApiHintRequest request, string? version,
        Action close, Action<string> replace, Action? undo)
    {
        var closeButton = Button("Закрыть", close);
        closeButton.VerticalAlignment = VerticalAlignment.Top;
        var path = Code(field.Path);
        path.FontWeight = FontWeight.SemiBold;
        var heading = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
        Add(heading, new StackPanel { Spacing = 3, Children = { Note("Описание поля API"), path } }, 0);
        Add(heading, closeButton, 0, 1);
        string media = request.ContentType?.Split(';', 2)[0].Trim() ?? "JSON";
        string source = request.Response ? $"Ответ {request.Status}" : "Запрос";
        var content = new StackPanel { Spacing = 8, Children =
        {
            heading, Note($"{source} · {media}" + (version == null ? "" : $" · контракт {version}"))
        }};
        AutomationProperties.SetName(content, "Описание поля API");
        if (field.Schema.Description is { Length: > 0 } description) content.Children.Add(Code(description, monospace: false));
        var facts = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10, RowSpacing = 3 };
        var types = field.Schema.Types.Select(TypeLabel);
        string type = string.Join(" / ", types);
        Fact("Тип", (type.Length == 0 ? "Не указан" : type) + (field.Schema.Format is { } format ? $" ({format})" : ""), 0);
        Fact("Обязательность", field.Required switch { true => "Обязательное", false => "Необязательное", _ => "Не указана" }, 1);
        Fact("В черновике", value ?? "Составное значение", 2);
        content.Children.Add(facts);
        if (undo != null) content.Children.Add(Button("Отменить правку", undo));

        var options = field.Schema.Values;
        if (options.Length > 0)
        {
            var current = value == null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(value);
            if (current is { } actual && !options.Any(item => JsonElement.DeepEquals(item, actual)))
            {
                var warning = Note();
                Message(warning, "Вне значений контракта", "Error");
                content.Children.Add(warning);
            }
            content.Children.Add(Label("Допустимые значения"));
            string? selected = null;
            var buttons = new WrapPanel { ItemSpacing = 5, LineSpacing = 5 };
            var insert = Button("Вставить в черновик", () => { if (selected != null) replace(selected); });
            insert.IsEnabled = false;
            foreach (var option in options)
            {
                string literal = option.GetRawText();
                var label = Code(literal);
                label.IsHitTestVisible = false;
                var choice = new ToggleButton { Content = label, Classes = { "tool" }, IsEnabled = value != null && IsScalar(option) };
                AutomationProperties.SetName(choice, literal);
                choice.IsCheckedChanged += (_, _) =>
                {
                    if (choice.IsChecked == true)
                    {
                        selected = literal;
                        foreach (var other in buttons.Children.OfType<ToggleButton>())
                            if (!ReferenceEquals(other, choice)) other.IsChecked = false;
                    }
                    else if (selected == literal) selected = null;
                    insert.IsEnabled = selected != null;
                };
                buttons.Children.Add(choice);
            }
            content.Children.Add(buttons);
            if (value != null) content.Children.Add(insert);
        }
        else content.Children.Add(Note("Список допустимых значений не задан."));

        if (value != null)
        {
            var input = Input("", "Своё JSON-значение");
            input.Watermark = "Своё JSON-значение";
            var error = Note();
            var entry = new StackPanel { IsVisible = false, Spacing = 5, Children =
            {
                input, Button("Применить к полю", ApplyManual), error
            }};
            content.Children.Add(Button("Ввести своё значение…", () =>
            {
                entry.IsVisible = true;
                input.Text = value;
                input.Focus();
                input.SelectAll();
            }));
            content.Children.Add(entry);
            input.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                ApplyManual();
            };

            void ApplyManual()
            {
                try
                {
                    using var document = JsonDocument.Parse(input.Text ?? "");
                    if (IsScalar(document.RootElement)) replace(document.RootElement.GetRawText());
                    else Message(error, "Введите одно скалярное JSON-значение.", "Error");
                }
                catch (JsonException) { Message(error, "Введите корректное JSON-значение.", "Error"); }
            }
        }
        return content;

        void Fact(string title, string text, int row)
        {
            facts.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Add(facts, Note(title), row);
            Add(facts, Code(text, monospace: row == 2), row, 1);
        }
    }

    private static SelectableTextBlock Code(string text, bool monospace = true)
    {
        var line = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (monospace)
            line.Bind(TextBlock.FontFamilyProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("CodeFont"));
        return line;
    }

    private static bool IsScalar(JsonElement value) => value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array);

    private static string TypeLabel(string type) => type switch
    {
        "string" => "Строка", "number" => "Число", "integer" => "Целое число", "boolean" => "Логический",
        "object" => "Объект", "array" => "Массив", _ => type
    };
}
