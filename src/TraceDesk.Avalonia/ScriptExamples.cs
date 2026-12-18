using Avalonia;
using Avalonia.Controls;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed record ScriptExample(string Title, bool Response, string NativeCode, string CompatibleCode);

internal static class ScriptExamples
{
    internal static readonly ScriptExample[] All =
    [
        new("Добавить заголовок запроса", false,
            """message.headers.push({ name: "X-Test", value: "local" });""",
            """
            function onRequest(context, url, request) {
                request.headers["X-Test"] = "local";
                return request;
            }
            """),
        new("Изменить поле JSON-ответа", true,
            """
            const data = JSON.parse(message.body);
            const item = Array.isArray(data) ? data[0] : data;
            if (item && typeof item === "object") {
                item.available = false;
                message.body = JSON.stringify(data);
            }
            """,
            """
            function onResponse(context, url, request, response) {
                const item = Array.isArray(response.body) ? response.body[0] : response.body;
                if (item && typeof item === "object") item.available = false;
                return response;
            }
            """),
        new("Вывести HTTP-статус в консоль", true, """console.log("HTTP", message.status);""",
            """
            function onResponse(context, url, request, response) {
                console.log("HTTP", response.statusCode);
                return response;
            }
            """)
    ];

    internal static async Task<ScriptExample?> Choose(Window owner, bool compatible, bool requestEnabled, bool responseEnabled, bool separateDraft)
    {
        var dialog = new Window { Title = "Примеры скриптов", Width = 590, Height = 400, MinWidth = 350,
            MinHeight = 250, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var choices = All.Where(example => !compatible || (example.Response ? responseEnabled : requestEnabled)).ToArray();
        if (choices.Length == 0) return null;
        var list = new ComboBox { ItemsSource = choices.Select(example => example.Title).ToArray(), SelectedIndex = 0 };
        var code = new ToolTextEditor("Код примера", editable: false, "JavaScript");
        var target = Note();
        void Select()
        {
            var example = choices[list.SelectedIndex];
            target.Text = (compatible ? ScriptRuleEditor.HooksLabel : "TraceDesk") + (example.Response ? " · Ответ" : " · Запрос");
            code.Text = compatible ? example.CompatibleCode : example.NativeCode;
        }
        list.SelectionChanged += (_, _) => Select();
        Select();
        var root = new Grid { Margin = new Thickness(12), RowSpacing = 8, RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Add(root, list, 0);
        Add(root, code, 1);
        Add(root, Footer(target, Button("Отмена", dialog.Close),
            Button(separateDraft ? "Открыть в новом черновике" : "Вставить", () => dialog.Close(choices[list.SelectedIndex]), primary: true)), 2);
        dialog.Content = root;
        return await WindowChrome.ShowDialog<ScriptExample?>(dialog, owner, "Script");
    }
}
