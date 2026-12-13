using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class ApiCatalogChecks
{
    private const string Native = """
    {"format":"tracedesk.api-catalog","formatVersion":1,"api":{"name":"API магазина","environment":"Тестовый стенд","host":"shop.test"},"methods":[{"method":"GET","path":"/api/v1/orders/{orderId}","name":"Получить заказ","version":"1.3","description":"Возвращает состояние заказа и его позиции по идентификатору.","parameters":[{"name":"orderId","in":"path","type":"string","required":true,"description":"Идентификатор заказа"},{"name":"view","in":"query","type":"string","required":false,"enum":["summary","full"],"description":"Сокращённая или полная карточка"}],"responses":{"200":{"description":"Заказ найден.","fields":{"status":{"type":"string","required":true,"enum":["new","paid","cancelled"],"description":"Текущий статус заказа"},"total":{"type":"number","required":false,"description":"Сумма заказа"},"items":{"type":"array","required":false,"description":"Позиции заказа","items":{"type":"object","fields":{"sku":{"type":"string","required":true,"description":"Артикул позиции"}}}}}},"404":{"description":"Заказ с этим идентификатором отсутствует.","fields":{"code":{"type":"string","required":true,"enum":["ORDER_NOT_FOUND"],"description":"Код ошибки поиска"},"message":{"type":"string","required":false,"description":"Сообщение для пользователя"}}}}}]}
    """;

    private const string OpenApiYaml = """
    openapi: 3.1.1
    info:
      title: API магазина
      version: '2.0'
    servers:
      - url: https://shop.test/{tenant}
        description: Тестовый стенд
        variables:
          tenant:
            default: shop
            enum: [shop, mobile]
      - url: https://backup.shop.test
    paths:
      '/api/v1/orders/{orderId}':
        parameters:
          - $ref: '#/components/parameters/OrderId'
          - name: view
            in: query
            schema: {type: string, enum: [base]}
        get:
          summary: Получить заказ
          description: Описание операции
          x-tracedesk-version: '1.3'
          parameters:
            - name: view
              in: query
              schema: {type: string, enum: [summary, full]}
            - name: X-Store
              in: header
              required: true
              schema: {type: string}
            - name: locale
              in: cookie
              schema: {type: string}
          requestBody:
            description: Формат параметров
            required: true
            content:
              application/json:
                schema: {type: object, properties: {ids: {type: array, items: {type: integer}}}}
              text/plain:
                schema: {type: string}
          responses:
            200:
              $ref: '#/components/responses/Order'
            4XX:
              description: Ошибка клиента
            default:
              description: Остальные ответы
        head:
          summary: Проверить заказ
          responses: {'204': {description: Только заголовки}}
    components:
      parameters:
        OrderId:
          name: orderId
          in: path
          required: true
          schema: {type: string, format: uuid}
      responses:
        Order:
          description: Заказ найден
          content:
            application/json:
              schema:
                type: object
                required: [status]
                properties:
                  status:
                    $ref: '#/components/schemas/Status'
                    description: Статус именно этого ответа
                  label:
                    enum: [1, false, 'true', null]
                  items:
                    type: array
                    items:
                      type: object
                      required: [sku]
                      properties: {sku: {type: string}}
            text/plain:
              schema: {type: string}
      schemas:
        Status:
          type: string
          description: Общее описание статуса
          enum: [new, paid, cancelled]
    """;

    private const string OpenApi30 = """
    {"openapi":"3.0.3","info":{"title":"Старое API","version":"1"},"paths":{"/items/{id}":{"parameters":[{"$ref":"#/components/parameters/Identifier"}],"get":{"responses":{"200":{"description":"OK","content":{"application/json":{"schema":{"$ref":"#/components/schemas/Value"}}}}}}}},"components":{"parameters":{"Identifier":{"name":"id","in":"path","required":true,"schema":{"type":"integer"}}},"schemas":{"Value":{"type":"string","nullable":true,"enum":["ok",null]}}}}
    """;

    internal static void Run(MainWindow owner, string profile)
    {
        var native = ApiCatalogExchange.Read(Native);
        var yaml = ApiCatalogExchange.Read(OpenApiYaml);
        var legacy = ApiCatalogExchange.Read(OpenApi30);
        Require(JsonNode.DeepEquals(JsonNode.Parse(Native), JsonNode.Parse(ApiCatalogExchange.Write(native.Document, ApiCatalogFileFormat.TraceDeskJson))),
            "the exact native sample survives full JSON round-trip");
        var get = yaml.Document.Methods.Single(method => method.Method == "GET");
        var response = get.Responses.Single(row => row.Code == "200");
        var schema = response.Content["application/json"]!;
        Require(yaml.Warnings.Length == 0 && yaml.Document.Api.Servers.Length == 2 &&
            yaml.Document.Api.Servers[0].Variables["tenant"].Values.SequenceEqual(["shop", "mobile"]) &&
            get.Parameters.Select(parameter => parameter.Location).SequenceEqual(["path", "query", "header", "cookie"]) &&
            get.Parameters[0].Schema?.Format == "uuid" && get.Parameters[1].Schema!.Values.Select(item => item.GetString()).SequenceEqual(["summary", "full"]),
            "YAML preserves server variables, inherited parameter references and operation-level overrides");
        Require(get.RequestBody is { Required: true } body && body.Content.Count == 2 && response.Content.Count == 2 &&
            get.Responses.Select(row => row.Code).SequenceEqual(["200", "4XX", "default"]) &&
            schema.Fields["status"].Description == "Статус именно этого ответа" && schema.Fields["status"].Values.Length == 3 &&
            schema.Fields["items"].Items!.Required.SequenceEqual(["sku"]) &&
            schema.Fields["label"].Values.Select(value => value.ValueKind).SequenceEqual([JsonValueKind.Number, JsonValueKind.False, JsonValueKind.String, JsonValueKind.Null]),
            "OpenAPI 3.1 preserves formats, statuses, local ref descriptions and typed nested schemas");
        Require(legacy.Document.Methods.Single().Parameters.Single().Required && legacy.Document.Methods.Single().Responses.Single()
            .Content["application/json"]!.Types.SequenceEqual(["string", "null"]), "OpenAPI 3.0 JSON reads local refs and nullable schemas");

        foreach (var import in new[] { native, yaml, legacy })
            foreach (var format in Enum.GetValues<ApiCatalogFileFormat>())
            {
                string path = Directory.CreateDirectory(Path.Combine(profile, Guid.NewGuid().ToString("N"))).FullName;
                var store = new ApiCatalogStore(path);
                var text = ApiCatalogExchange.Write(import.Document, format);
                if (format == ApiCatalogFileFormat.OpenApiYaml) Require(text.Contains("\n", StringComparison.Ordinal) && !text.TrimStart().StartsWith('{'), "YAML export emits YAML");
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
                var again = ApiCatalogExchange.ReadAsync(input).GetAwaiter().GetResult();
                Require(ApiCatalogStore.Equivalent(again.Document, import.Document), $"{import.Format} round-trips through {format}");
                store.Apply(store.Preview(again));
                Require(ApiCatalogStore.Equivalent(new ApiCatalogStore(path).Documents.Single(), import.Document),
                    $"{format} survives storing in a clean profile and reopening");
            }

        var managed = Directory.CreateDirectory(Path.Combine(profile, "api-plan")).FullName;
        var catalog = new ApiCatalogStore(managed);
        catalog.Apply(catalog.Preview(yaml));
        var same = catalog.Preview(yaml);
        Require(!same.HasChanges && same.Rows.All(row => row.Change == ApiCatalogChange.Unchanged), "an identical file is unchanged");
        var change = yaml with { Document = yaml.Document with { Methods = [get with { Description = "Новая версия описания" }] } };
        var plan = catalog.Preview(change);
        Require(plan.Rows.Single().Change == ApiCatalogChange.Updated && catalog.Documents.Single().Methods.Single(method => method.Method == "GET").Description == get.Description,
            "preview detects an update without modifying the current catalog");
        catalog.Apply(plan);
        var reopened = new ApiCatalogStore(managed);
        Require(reopened.Documents.Single().Methods.Length == 2 && !reopened.Preview(change).HasChanges &&
            reopened.Documents.Single().Methods.Single(method => method.Method == "GET").Description == "Новая версия описания",
            "an update writes once, survives restart and preserves methods outside the import");
        var subset = yaml.Document with { Methods = [get] };
        Require(ApiCatalogExchange.Read(ApiCatalogExchange.Write(subset, ApiCatalogFileFormat.OpenApiJson)).Document.Methods.Single().Method == "GET",
            "the selected single-operation output excludes the other method");

        var duplicate = JsonNode.Parse(Native)!.AsObject();
        var operations = duplicate["methods"]!.AsArray();
        var conflicting = operations[0]!.DeepClone();
        conflicting["name"] = "Другая операция";
        operations.Add(conflicting);
        Reject(() => ApiCatalogExchange.Read(duplicate.ToJsonString()), "conflicting duplicate operations are rejected");
        Reject(() => ApiCatalogExchange.Read(OpenApi30.Replace("3.0.3", "3.2.0", StringComparison.Ordinal)), "unsupported OpenAPI versions are rejected");
        var partial = ApiCatalogExchange.Read(OpenApi30.Replace("#/components/schemas/Value", "https://spec.test/value", StringComparison.Ordinal));
        Require(partial.Warnings.Any(warning => warning.Contains("GET /items/{id}", StringComparison.Ordinal) &&
            warning.Contains("https://spec.test/value", StringComparison.Ordinal)), "unsupported references are reported against the operation");
        var invalid = ApiCatalogExchange.Read(Native.Replace("\"method\":\"GET\"", "\"method\":\"UNKNOWN\"", StringComparison.Ordinal));
        Require(invalid.Warnings.Length == 1 && !catalog.Preview(invalid).HasChanges, "all-skipped imports cannot modify the catalog");

        CheckUi(owner, profile, native, yaml);
        Console.WriteLine("PASS API: native, OpenAPI JSON/YAML, preview, storage, catalog navigation and selected export options");
        CheckHints(owner, profile, native.Document, yaml.Document);
        Console.WriteLine("PASS API hints: matching, profile setting, inspector, local map and paused requests/responses");
    }

    private static void CheckHints(MainWindow owner, string profile, ApiCatalogDocument native, ApiCatalogDocument yaml)
    {
        const string url = "https://shop.test/api/v1/orders/123?view=*";
        var known = native.Methods.Single();
        var exact = known with { Path = "/api/v1/orders/123" };
        Require(ApiCatalogMatcher.Find([native], "GET", url).Method == known &&
            ApiCatalogMatcher.Find([native with { Methods = [known, exact] }], "GET", url).Method == exact &&
            ApiCatalogMatcher.Find([native, native], "GET", url).Kind == ApiCatalogMatchKind.Ambiguous &&
            ApiCatalogMatcher.Find([native], "GET", url.Replace("shop.test", "other.test")).Kind == ApiCatalogMatchKind.Missing &&
            ApiCatalogMatcher.Find([yaml], "GET", "https://shop.test/mobile/api/v1/orders/123").Kind == ApiCatalogMatchKind.Found,
            "API matching uses method, server and path, including server variables, exact-path precedence and ambiguity");
        var noHost = native with { Api = native.Api with { Host = null, Servers = [] }, Methods = [exact] };
        var relative = noHost with { Api = noHost.Api with { Servers = [new("/mobile", null, [])] } };
        Require(ApiCatalogMatcher.Find([noHost], "GET", url).Method == exact &&
            ApiCatalogMatcher.Find([noHost], "POST", url).Kind == ApiCatalogMatchKind.Missing &&
            ApiCatalogMatcher.Find([noHost, noHost], "GET", url).Kind == ApiCatalogMatchKind.Ambiguous &&
            ApiCatalogMatcher.Find([native, noHost], "GET", url).Method == known &&
            ApiCatalogMatcher.Find([relative], "GET", "https://shop.test/mobile/api/v1/orders/123").Method == exact,
            "hostless imports match an unambiguous method and path, with a matching server taking precedence");
        var response = new Packet { Status = 200, Headers = [new("Content-Type", "application/json")],
            Text = """{"status":"new","items":[{"status":"stocked"}]}""" };
        var request = new Packet { Url = url, Method = "GET" };
        var now = DateTimeOffset.UtcNow;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var store = ((Task<ApiCatalogStore>)Call("LoadApiCatalog")!).GetAwaiter().GetResult();
        var standard = known.Responses[0].Content["application/json"]!;
        var items = standard.Fields["items"];
        var nested = items.Items! with { Fields = new(items.Items!.Fields)
        {
            ["status"] = standard.Fields["status"] with { Description = "Статус позиции заказа" }
        } };
        var schema = standard with { Fields = new(standard.Fields) { ["items"] = items with { Items = nested } } };
        var matching = known with { Responses = [known.Responses[0] with { Content = new() { ["application/json"] = schema } }, known.Responses[1]] };
        store.Apply(store.Preview(new("Fixture", native with { Methods = [matching] }, [])));
        var session = (TraceSession)typeof(MainWindow).GetField("session", members)!.GetValue(owner)!;
        session.Import([new(request, response, now, 0), new(new Packet { Url = url, Method = "POST" }, response, now, 0)]);
        Call("RefreshJournal");
        var journal = owner.FindControl<DataGrid>("Journal")!;
        Wait(() => journal.ItemsSource?.OfType<Exchange>().Count(row => row.Request.Url == url) == 2);
        var rows = journal.ItemsSource!.OfType<Exchange>().Where(row => row.Request.Url == url).ToArray();
        var entry = rows.Single(row => row.Request.Method == "GET");
        var undocumented = rows.Single(row => row.Request.Method == "POST");
        var toggle = owner.FindControl<ToggleButton>("ApiHintsToggle")!;
        string? HintStatus() => AutomationProperties.GetHelpText(toggle);
        var inspector = owner.FindControl<PacketInspector>("ResponseInspector")!;
        var tree = inspector.FindControl<TreeView>("BodyTree")!;
        journal.SelectedItem = entry;
        var tabs = inspector.FindControl<TabControl>("Tabs")!;
        var treeTab = inspector.FindControl<TabItem>("TreeTab")!;
        var bodyTab = inspector.FindControl<TabItem>("BodyTab")!;
        tabs.SelectedItem = treeTab;
        Wait(() => tree.Items.Count == 1);
        Require(toggle.IsChecked == false && toggle.Content is IconGlyph { Kind: "Info" } &&
            owner.FindControl<Border>("ApiHintsNotice") == null && string.IsNullOrEmpty(HintStatus()) &&
            !FieldHint().Contains("Текущий статус заказа", StringComparison.Ordinal),
            "a clean profile starts with hints off");
        toggle.IsChecked = true;
        Wait(() => FieldHint().Contains("Текущий статус заказа", StringComparison.Ordinal) && FieldHint().Contains("\"cancelled\"", StringComparison.Ordinal));
        Require(string.IsNullOrEmpty(HintStatus()) && ReadSetting(), "matching inspector fields gain accessible descriptions and typed values, and the switch persists");
        tabs.SelectedItem = bodyTab;
        CheckBodyMenu("\"status\"", "$.status", "Текущий статус заказа", pointer: true);
        CheckBodyMenu("\"new\"", "$.status", "Текущий статус заказа", pointer: true);
        CheckBodyMenu("\"stocked\"", "$.items[0].status", "Статус позиции заказа", pointer: true);
        CheckBodyMenu("\"stocked\"", "$.items[0].status", "Статус позиции заказа", pointer: false);
        tabs.SelectedItem = treeTab;
        journal.SelectedItem = undocumented;
        Wait(() => HintStatus() == "Для POST /api/v1/orders/123 нет описания API.");
        Require(ToolTip.GetTip(toggle)?.ToString()?.Contains(HintStatus()!, StringComparison.Ordinal) == true,
            "missing methods are reported by the icon tooltip without an inspector row");

        journal.SelectedItem = entry;
        Call("OpenMapEditor", null, entry);
        Wait(() => owner.GetVisualDescendants().OfType<MapRuleEditor>().Any());
        var map = owner.GetVisualDescendants().OfType<MapRuleEditor>().Single();
        CheckEditorField(map, "тело · status", "Текущий статус заказа", "cancelled", editDraft: true);
        Call("CloseWorkspace", map);
        var hints = new ApiEditorHintContext(() => Task.FromResult(new ApiCatalogStore(profile)), _ => { });
        CheckPause("Request", request, "query · view", "Сокращённая или полная карточка", "full");
        CheckPause("Response", response, "тело · status", "Текущий статус заказа", "cancelled");
        Call("OpenMapEditor", null, undocumented);
        Wait(() => owner.GetVisualDescendants().OfType<MapRuleEditor>().Any());
        map = owner.GetVisualDescendants().OfType<MapRuleEditor>().Single();
        Wait(() => EditorToggle(map) != null);
        Require(EditorToggle(map)!.IsChecked == false, "a newly opened editor starts with caret-follow off");
        EditorToggle(map)!.IsChecked = true;
        Button? OpenDescription() => map.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            AutomationProperties.GetName(button) == "Описание API…" || Equals(button.Content, "Описание API…"));
        Wait(() => OpenDescription() != null);
        OpenDescription()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => owner.OwnedWindows.OfType<ApiCatalogWindow>().Any(window => window.IsVisible));
        var catalogWindow = owner.OwnedWindows.OfType<ApiCatalogWindow>().Single();
        var preview = catalogWindow.PreviewImport("post.tracedesk.json", new("TraceDesk", native with { Methods = [matching with { Method = "POST" }] }, []));
        Click(Dialog(catalogWindow, "Предпросмотр импорта API"), "Применить к каталогу");
        Wait(() => preview.IsCompleted);
        preview.GetAwaiter().GetResult();
        catalogWindow.Close();
        CheckEditorField(map, "тело · status", "Текущий статус заказа", "cancelled", alreadyActive: true);
        Require(OpenDescription() == null, "a map editor opened before import updates its hints once the contract is added");
        Call("CloseWorkspace", map);

        toggle.IsChecked = false;
        journal.SelectedItem = undocumented;
        Require(string.IsNullOrEmpty(HintStatus()) && !ReadSetting(), "disabling hints clears the warning and persists the disabled choice");
        journal.SelectedItem = entry;
        Wait(() => tree.Items.Count == 1);
        Require(!FieldHint().Contains("Текущий статус заказа", StringComparison.Ordinal), "disabling hints clears the displayed field description");
        tabs.SelectedItem = bodyTab;
        CheckBodyMenu("\"new\"", null, null, pointer: true);

        object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, members)!.Invoke(owner, args);

        void CheckBodyMenu(string token, string? path, string? description, bool pointer)
        {
            var editor = (ToolTextEditor)bodyTab.Content!;
            var view = editor.TextArea.TextView;
            Wait(() => editor.IsEffectivelyVisible && view.VisualLinesValid && view.Bounds.Width > 0);
            int offset = editor.Text.IndexOf(token, StringComparison.Ordinal) + 2;
            var menu = editor.ContextMenu!;
            if (pointer)
            {
                editor.CaretOffset = 0;
                var location = new TextViewPosition(editor.Document.GetLocation(offset));
                var position = view.GetVisualPosition(location, VisualYPosition.LineMiddle) - view.ScrollOffset;
                var point = view.TranslatePoint(position + new Vector(2, 0), owner)!.Value;
                owner.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
                owner.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
            }
            else
            {
                editor.CaretOffset = offset;
                editor.TextArea.Focus();
                owner.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
                owner.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            }
            Wait(() => menu.IsOpen);
            var item = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Описание поля API"));
            Require(item.IsVisible == (path != null), $"field description menu availability for {token}");
            if (path == null) { menu.Close(); return; }
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            var dialog = Dialog(owner, "Описание поля API");
            var lines = dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Select(block => block.Text).ToArray();
            Require(lines.Contains(path) && lines.Any(line => line?.Contains(description!, StringComparison.Ordinal) == true),
                $"the field at {token} is resolved to the exact path {path}");
            Click(dialog, "Закрыть");
        }

        string FieldHint()
        {
            if (tree.Items.FirstOrDefault() is not TreeViewItem root) return "";
            root.IsExpanded = true;
            return root.Items.OfType<TreeViewItem>().FirstOrDefault(node =>
                AutomationProperties.GetName(node)?.StartsWith("status ", StringComparison.Ordinal) == true) is { } field
                ? AutomationProperties.GetHelpText(field) ?? "" : "";
        }

        bool ReadSetting()
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(profile, "journal-ui.json")));
            return document.RootElement.TryGetProperty("ApiHintsEnabled", out var setting) && setting.GetBoolean();
        }

        void CheckPause(string stage, Packet message, string field, string description, string value)
        {
            var pause = new PendingPause(stage, "Проверка API", message, request);
            var queue = new PauseQueueWindow(hints, () => { });
            queue.Refresh([pause]);
            WindowChrome.Show(queue, owner, "Pause");
            try
            {
                var editor = queue.GetVisualDescendants().OfType<BreakpointPauseEditor>().Single();
                Require(!queue.IsDialog && queue.OwnedWindows.Count == 0 && TopLevel.GetTopLevel(editor) == queue,
                    "the paused exchange editor is embedded in the modeless queue");
                CheckEditorField(editor, field, description, value, editDraft: stage == "Response");
                Require(!pause.Completion.IsCompleted, "using API hints leaves the live message paused");
            }
            finally { queue.Close(); }
        }

        static ToggleButton? EditorToggle(Control editor) => editor.GetVisualDescendants().OfType<ToggleButton>()
            .FirstOrDefault(item => AutomationProperties.GetName(item) == "Подсказки API");

        static void CheckEditorField(Control editor, string field, string description, string value, bool editDraft = false,
            bool alreadyActive = false)
        {
            if (field.StartsWith("query", StringComparison.Ordinal))
            {
                Wait(() => editor.GetVisualDescendants().OfType<Expander>().Any(item => AutomationProperties.GetName(item) == "Параметры API"));
                var expander = editor.GetVisualDescendants().OfType<Expander>().Single(item => AutomationProperties.GetName(item) == "Параметры API");
                expander.IsExpanded = true;
                Wait(() => expander.GetVisualDescendants().OfType<ComboBox>().Any());
                expander.GetVisualDescendants().OfType<ComboBox>().Single().SelectedItem = field;
                Wait(() => expander.GetVisualDescendants().OfType<SelectableTextBlock>().Any(label =>
                    label.Text?.Contains(description, StringComparison.Ordinal) == true && label.Text.Contains($"\"{value}\"", StringComparison.Ordinal)));
                return;
            }

            ToolTextEditor? BodyEditor() => editor.GetVisualDescendants().OfType<ToolTextEditor>().FirstOrDefault(control =>
                AutomationProperties.GetName(control) is "Тело ответа" or "Тело обмена");
            Wait(() => BodyEditor() is { IsEffectivelyVisible: true, Bounds.Width: > 0 });
            var body = BodyEditor()!;
            var follow = EditorToggle(editor)!;
            Require(follow.Content is IconGlyph { Kind: "Info" } && follow.IsChecked == alreadyActive,
                "the editor has an icon-only toggle with independent initial state");
            if (editor is MapRuleEditor)
                Require(FindButton(editor, "Преобразовать JSON").Content is IconGlyph { Kind: "JsonBraces" },
                    "the map transformation uses the same braces icon as the inspector");
            string original = body.Text;
            int rootOffset = original.IndexOf("\"status\"", StringComparison.Ordinal) + 2;
            int nestedOffset = original.IndexOf("\"stocked\"", StringComparison.Ordinal) + "\"stocked\"".Length;
            body.CaretOffset = rootOffset;
            if (!alreadyActive)
                Require(!VisibleText("$.status"), "moving the caret before enabling hints keeps the card closed");
            follow.IsChecked = true;
            Wait(() => VisibleText("$.status") && VisibleText(description));
            body.CaretOffset = nestedOffset;
            Wait(() => VisibleText("$.items[0].status") && VisibleText("Статус позиции заказа"));
            Require(body.CaretOffset == nestedOffset, "following the exact nested field leaves the caret and selection intact");
            follow.IsChecked = false;
            body.CaretOffset = rootOffset;
            Require(!VisibleText("$.status") && !VisibleText("$.items[0].status"), "turning off the toggle closes the follow card");
            follow.IsChecked = true;
            Wait(() => VisibleText("$.status"));
            ToggleButton EnumValue() => editor.GetVisualDescendants().OfType<ToggleButton>()
                .Single(item => AutomationProperties.GetName(item) == $"\"{value}\"" && item.IsEffectivelyVisible);
            Require(EnumValue().IsEnabled && body.Text == original, "opening a field card leaves the draft unchanged");
            if (!editDraft) return;

            EnumValue().IsChecked = true;
            Click(editor, "Вставить в черновик");
            Require(body.Text == original.Replace("\"new\"", $"\"{value}\"", StringComparison.Ordinal) && VisibleText("$.status"),
                "insertion edits only the chosen JSON literal and keeps its card open");
            Click(editor, "Отменить правку");
            Require(body.Text == original, "undo restores the exact original draft");

            Click(editor, "Ввести своё значение…");
            var manual = editor.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Своё JSON-значение" && box.IsEffectivelyVisible);
            manual.Text = "\"refunded\"";
            Click(editor, "Применить к полю");
            Wait(() => editor.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Вне значений контракта"));
            Require(body.Text.Contains("\"refunded\"", StringComparison.Ordinal), "custom JSON scalar can be used outside the enum");
            Click(editor, "Отменить правку");
            Require(body.Text == original, "manual replacement is one undo operation");

            Click(editor, "Закрыть");
            var top = (Window)TopLevel.GetTopLevel(body)!;
            var view = body.TextArea.TextView;
            Wait(() => view.VisualLinesValid && view.Bounds.Width > 0);
            int pointerOffset = original.IndexOf("\"stocked\"", StringComparison.Ordinal) + 2;
            var nested = new TextViewPosition(body.Document.GetLocation(pointerOffset));
            var position = view.GetVisualPosition(nested, VisualYPosition.LineMiddle) - view.ScrollOffset;
            var point = view.TranslatePoint(position + new Vector(2, 0), top)!.Value;
            top.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
            top.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
            var menu = body.ContextMenu!;
            Wait(() => menu.IsOpen);
            menu.Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            Wait(() => VisibleText("$.items[0].status") && VisibleText("Статус позиции заказа"));
            Require(follow.IsChecked == false, "a single context-menu description does not activate follow mode");

            bool VisibleText(string text) => editor.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Any(label => label.Text == text && label.IsEffectivelyVisible);
        }
    }

    private static void CheckUi(MainWindow owner, string profile, ApiCatalogImport native, ApiCatalogImport yaml)
    {
        string path = Path.Combine(profile, "api-catalog.json");
        var command = owner.FindControl<MenuItem>("ApiCatalogMenu")!;
        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(() => owner.OwnedWindows.OfType<ApiCatalogWindow>().Any(window => window.IsVisible));
        var window = owner.OwnedWindows.OfType<ApiCatalogWindow>().Single();
        Require(!window.IsDialog && (window.Content is WindowChrome) == OperatingSystem.IsWindows(),
            "the API catalog uses the shared Windows caption and remains modeless");
        var tree = window.GetVisualDescendants().OfType<TreeView>().Single();
        var search = window.GetVisualDescendants().OfType<TextBox>().Single();
        var preview = window.PreviewImport("shop.tracedesk.json", native);
        var prompt = Dialog(window, "Предпросмотр импорта API");
        Require(prompt.IsDialog, "the import confirmation still opens modally inside the catalog");
        Require(prompt.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "shop.tracedesk.json · TraceDesk (.tracedesk.json) v1") && !File.Exists(path),
            "preview shows provenance and has not saved the catalog");
        Click(prompt, "Отмена");
        Wait(() => preview.IsCompleted);
        preview.GetAwaiter().GetResult();
        Require(!File.Exists(path) && tree.Items.Count == 0, "cancelling the preview does not write or refresh any items");

        Import(window, native);
        var baseRoute = Levels((TreeViewItem)tree.Items[0]!).ToArray();
        Require(AutomationProperties.GetName(baseRoute[0]) == "API магазина · Тестовый стенд · shop.test" &&
            baseRoute.Skip(1).Select(HeaderText).SequenceEqual(["/api/v1/orders/{orderId} · GET · Получить заказ"]),
            "a single method appears on the same row as its original route");
        search.Text = "GET /api/v1/orders";
        Wait(() => tree.Items.Count == 1 && Levels((TreeViewItem)tree.Items[0]!).Last().Header is TextBlock);
        var row = Levels((TreeViewItem)tree.Items[0]!).Last();
        row.IsSelected = true;
        Wait(() => row.IsEffectivelyVisible && row.GetVisualRoot() != null);
        Require(row.Focus(NavigationMethod.Tab), "a method in the catalog tree accepts keyboard focus");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
        tabs.SelectedIndex = 1;
        Wait(() => window.GetVisualDescendants().OfType<DataGrid>().Any(grid => Rows(grid).Contains("items[].sku")));
        Wait(() => window.GetVisualDescendants().OfType<SelectableTextBlock>().Any(label => label.IsEffectivelyVisible &&
            label.Text == "Допустимые значения: \"new\", \"paid\", \"cancelled\""));
        var status = window.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Статус ответа");
        status.SelectedItem = "404";
        Wait(() => window.GetVisualDescendants().OfType<DataGrid>().Any(grid => Rows(grid).Contains("code")));
        window.Width = window.MinWidth;
        ((App)global::Avalonia.Application.Current!).ApplyTheme("Harbor");
        Wait(() => window.ClientSize.Width <= window.MinWidth + 1);
        Require(FindButton(window, "Экспорт метода…").IsEffectivelyVisible,
            "method actions remain available at minimum width in Harbor");

        search.Clear();
        Import(window, yaml);
        Require(tree.Items.OfType<TreeViewItem>().Select(item => AutomationProperties.GetName(item)).Distinct().Count() == 2,
            "same-named API groups are distinguishable by address and environment in the tree");
        var leaves = tree.Items.OfType<TreeViewItem>().Select(item => Levels(item).First(node =>
            AutomationProperties.GetName(node)?.StartsWith("GET /", StringComparison.Ordinal) == true)).ToArray();
        tree.SelectedItems!.Clear();
        foreach (var leaf in leaves) tree.SelectedItems.Add(leaf);
        int selected = tree.SelectedItems!.Count;
        Require(selected == 2, "operations in two API groups can remain selected together");
        Click(window, "Экспорт выбранных…");
        prompt = Dialog(window, "Экспорт описаний API");
        var format = prompt.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Формат файла");
        Require(format.Items.OfType<string>().SequenceEqual(["OpenAPI (.yaml)", "OpenAPI (.json)", "TraceDesk (.tracedesk.json)"]) &&
            prompt.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "API для текущего файла").Items.Count == 2,
            "export offers all formats and selects an API group without changing the tree selection");
        Require(prompt.GetVisualDescendants().OfType<TextBlock>().Any(label =>
            label.Text?.Contains("Методов: 1 · GET /api/v1/orders/{orderId}", StringComparison.Ordinal) == true),
            "the export dialog shows which API and operation will go into the file");
        Click(prompt, "Отмена");
        Require(tree.SelectedItems!.Count == selected, "cancelling export preserves selection");

        var method = native.Document.Methods.Single();
        var promo = method with { Method = "POST", Path = method.Path + "/promo", Name = "Применить промокод" };
        var rejected = method with { Path = "/api/v1/orders/search", Name = "Найти заказы" };
        var incoming = native with { Document = new(native.Document.Api with { Name = "Из файла" }, [promo, rejected]) };
        preview = window.PreviewImport("subset.tracedesk.json", incoming);
        prompt = Dialog(window, "Предпросмотр импорта API");
        var choices = prompt.GetVisualDescendants().OfType<ListBox>().Single();
        var target = prompt.GetVisualDescendants().OfType<ComboBox>().Single();
        Require(choices.Items.Count == 2 && choices.SelectedItems!.Count == 2, "native import previews selectable methods as a list");
        Wait(() => choices.GetVisualDescendants().OfType<CheckBox>().Count(check => check.IsChecked == true) == 2);
        Click(prompt, "Снять выбор");
        Require(!FindButton(prompt, "Применить к каталогу").IsEnabled, "empty selection cannot be applied");
        choices.SelectedItems!.Add(choices.Items.Cast<ApiCatalogImportRow>().Single(row => row.Method == promo));
        target.SelectedItem = target.Items.OfType<string>().Single(item => item == "API магазина · Тестовый стенд · shop.test");
        Require(choices.SelectedItems!.Count == 1, "changing the target group preserves the method selection");
        Click(prompt, "Применить к каталогу");
        Wait(() => preview.IsCompleted);
        preview.GetAwaiter().GetResult();
        var loaded = new ApiCatalogStore(profile);
        var existingGroup = loaded.Documents.Single(document => document.Api.Host == "shop.test");
        Require(existingGroup.Methods.Any(row => row.Identity == promo.Identity) &&
            existingGroup.Methods.All(row => row.Identity != rejected.Identity) &&
            loaded.Documents.All(document => document.Api.Name != "Из файла"), "only the selected method is applied to the chosen existing group");

        var root = tree.Items.OfType<TreeViewItem>().Single(item => AutomationProperties.GetName(item) == "API магазина · Тестовый стенд · shop.test");
        var branch = Levels(root).First(item => item.Items.Count > 0 && HeaderText(item)?.Contains("orders", StringComparison.Ordinal) == true);
        branch.IsExpanded = false;
        tree.SelectedItems!.Clear();
        tree.SelectedItems.Add(branch);
        Click(window, "Экспорт выбранных…");
        prompt = Dialog(window, "Экспорт описаний API");
        Require(prompt.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("Методов: 2", StringComparison.Ordinal) == true),
            "a collapsed hierarchy exports its operation and all descendants");
        Click(prompt, "Отмена");

        preview = window.PreviewImport("new-group.tracedesk.json", incoming);
        prompt = Dialog(window, "Предпросмотр импорта API");
        target = prompt.GetVisualDescendants().OfType<ComboBox>().Single();
        target.SelectedIndex = target.Items.Count - 1;
        Require(!FindButton(prompt, "Применить к каталогу").IsEnabled, "new groups require a name");
        prompt.GetVisualDescendants().OfType<TextBox>().Single(box =>
            AutomationProperties.GetName(box) == "Название новой группы").Text = "Другая группа";
        Wait(() => FindButton(prompt, "Применить к каталогу").IsEnabled);
        Click(prompt, "Применить к каталогу");
        Wait(() => preview.IsCompleted);
        preview.GetAwaiter().GetResult();
        Require(new ApiCatalogStore(profile).Documents.Single(document => document.Api.Name == "Другая группа").Methods.Length == 2,
            "selected methods can be imported into a newly named group");

        search.Text = "нет такого метода";
        Wait(() => tree.Items.Count == 0);
        Click(window, "Сбросить поиск");
        Wait(() => tree.Items.Count == 3);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Wait(() => !window.IsVisible);

        static IEnumerable<TreeViewItem> Levels(TreeViewItem item) => new[] { item }.Concat(item.Items.OfType<TreeViewItem>().SelectMany(Levels));
        static string? HeaderText(TreeViewItem item) => (item.Header as TextBlock)?.Text;
        static IEnumerable<string?> Rows(DataGrid grid) => grid.ItemsSource?.Cast<object>().Select(row =>
            row.GetType().GetProperty("Path")!.GetValue(row) as string) ?? [];
        static void Import(ApiCatalogWindow window, ApiCatalogImport source)
        {
            var task = window.PreviewImport("fixture", source);
            Click(Dialog(window, "Предпросмотр импорта API"), "Применить к каталогу");
            Wait(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
        }
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception(message);
    }

    private static Window Dialog(Window owner, string title)
    {
        Wait(() => owner.OwnedWindows.Any(window => window.Title == title && window.IsVisible));
        return owner.OwnedWindows.Single(window => window.Title == title && window.IsVisible);
    }

    private static Button FindButton(Control window, string name) => window.GetVisualDescendants().OfType<Button>()
        .Single(button => Equals(button.Content, name) || AutomationProperties.GetName(button) == name);
    private static void Click(Control window, string name) => FindButton(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Wait(Func<bool> done)
    {
        var end = DateTime.UtcNow.AddSeconds(12);
        while (!done() && DateTime.UtcNow < end)
        {
            using var slice = new CancellationTokenSource(TimeSpan.FromMilliseconds(15));
            Dispatcher.UIThread.MainLoop(slice.Token);
        }
        Require(done(), "catalog UI condition did not complete");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
