using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

internal static class ScriptPreviewDialog
{
    private sealed record MessageView(TextBox Code, TextBox Type, JsonTextView Body, Action<Packet?> DisplayResult);

    internal static void Show(Window owner, ScriptRule rule)
    {
        var root = Ui.Shell(owner, "Пробный запуск скрипта", out var window, 950, 620);
        window.MinWidth = Math.Min(window.Width, 690);
        Ui.Dock(root, Ui.HelpText($"Тестовый обмен · {TraceSession.SampleUrl} · выполняется локально, без отправки запроса."), Dock.Top);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Ui.Dock(root, footer, Dock.Bottom);
        var tabs = new TabControl();
        root.Children.Add(tabs);

        var request = new Packet { Method = rule.Method is "" or "ANY" ? "POST" : rule.Method, Url = TraceSession.SampleUrl };
        var response = new Packet { Status = 200 };
        var requestView = AddMessage(tabs, "Запрос", "HTTP-метод", request.Method, """{"limit": 2}""");
        var responseView = AddMessage(tabs, "Ответ", "HTTP-статус", "200", """
            [
              { "id": 1, "name": "Тестовый товар", "available": true },
              { "id": 2, "name": "Другой товар", "available": false }
            ]
            """);
        var console = Ui.Text("", multiline: true, readOnly: true);
        AutomationProperties.SetName(console, "Консоль пробного запуска");
        tabs.Items.Add(MainWindow.Tab("Консоль", console));
        tabs.SelectedIndex = rule.Format == ScriptRule.ProxymanFormat || string.IsNullOrWhiteSpace(rule.RequestCode) ? 1 : 0;

        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        window.Closed += (_, _) => cancellation.Cancel();
        footer.Children.Add(Ui.Button("Закрыть", window.Close));
        footer.Children.Add(Ui.Primary(Ui.AsyncButton("Выполнить", async () =>
        {
            if (!int.TryParse(responseView.Code.Text, out int status) || status is < 200 or > 599)
            {
                tabs.SelectedIndex = 1;
                Ui.Error(window, "Введите HTTP-статус от 200 до 599.");
                return;
            }
            var inputRequest = request.Clone();
            inputRequest.Method = new HttpMethod(requestView.Code.Text.Trim()).Method;
            inputRequest.Text = requestView.Body.Text;
            inputRequest.Headers = [new("Content-Type", requestView.Type.Text.Trim())];
            var inputResponse = response.Clone();
            inputResponse.Status = status;
            inputResponse.Text = responseView.Body.Text;
            inputResponse.Headers = [new("Content-Type", responseView.Type.Text.Trim())];
            requestView.DisplayResult(null);
            responseView.DisplayResult(null);
            console.Clear();
            try
            {
                var result = await Task.Run(() => RuleEngine.PreviewScriptAsync(rule, inputRequest, inputResponse, token), token);
                token.ThrowIfCancellationRequested();
                requestView.DisplayResult(result.Request);
                responseView.DisplayResult(result.Response);
                console.Text = string.Join(Environment.NewLine, result.Log);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        })));
        window.ShowDialog();
    }

    private static MessageView AddMessage(
        TabControl tabs, string name, string startLineLabel, string startLine, string body)
    {
        bool isRequest = name == "Запрос";
        var grid = new Grid { Margin = new Thickness(5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var code = Ui.Text(startLine);
        var type = Ui.Text("application/json");
        AutomationProperties.SetName(code, name + " · " + startLineLabel);
        AutomationProperties.SetName(type, name + " · Content-Type");
        var fields = new Grid();
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        var startField = new StackPanel { Margin = new Thickness(0, 0, 5, 0) };
        var typeField = new StackPanel();
        Ui.Field(startField, startLineLabel, code);
        Ui.Field(typeField, "Content-Type", type);
        Grid.SetColumn(typeField, 1);
        fields.Children.Add(startField);
        fields.Children.Add(typeField);
        grid.Children.Add(fields);

        var metadata = Ui.Text("", multiline: true, readOnly: true);
        metadata.Height = 48;
        metadata.TextWrapping = TextWrapping.NoWrap;
        metadata.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        AutomationProperties.SetName(metadata, name + " · HTTP-данные результата");
        var metadataField = new StackPanel();
        Ui.Field(metadataField, "HTTP-данные результата", metadata);
        Grid.SetColumn(metadataField, 2);
        grid.Children.Add(metadataField);

        var source = new JsonTextView(editable: true) { Text = body };
        var result = new JsonTextView();
        var formatSource = Ui.Button(IconKind.Script, "Форматировать JSON", () =>
        {
            try
            {
                var formatted = Ui.FormatJson(source.Text);
                if (formatted != source.Text) source.Document.Replace(0, source.Document.TextLength, formatted);
            }
            catch (JsonException error)
            {
                Ui.Error(Window.GetWindow(source),
                    $"Ошибка JSON в строке {(error.LineNumber ?? 0) + 1}, позиция {(error.BytePositionInLine ?? 0) + 1}.");
            }
            source.Focus();
        });
        formatSource.IsEnabled = !string.IsNullOrWhiteSpace(source.Text);
        source.TextChanged += (_, _) => formatSource.IsEnabled = !string.IsNullOrWhiteSpace(source.Text);
        var formatResult = new CheckBox { Content = "Форматировать JSON", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(formatResult, "Форматировать JSON в результате");
        string rawResult = "";
        void RefreshResult()
        {
            string displayed = rawResult;
            if (formatResult.IsChecked == true && !string.IsNullOrWhiteSpace(rawResult))
            {
                try { displayed = Ui.FormatJson(rawResult); }
                catch (JsonException) { }
            }
            result.Text = displayed;
        }
        formatResult.Checked += (_, _) => RefreshResult();
        formatResult.Unchecked += (_, _) => RefreshResult();
        void DisplayResult(Packet? packet)
        {
            metadata.Text = packet is null ? "" : FormatMetadata(packet, isRequest);
            rawResult = packet?.Text ?? "";
            RefreshResult();
        }

        var input = BodyPane(source, "Исходное тело", name + " · исходное тело", formatSource);
        var output = BodyPane(result, "Результат", name + " · результат", formatResult);
        Grid.SetRow(input, 1);
        Grid.SetRow(output, 1);
        Grid.SetColumn(output, 2);
        grid.Children.Add(input);
        grid.Children.Add(output);
        tabs.Items.Add(MainWindow.Tab(name, grid));
        return new(code, type, source, DisplayResult);
    }

    private static DockPanel BodyPane(JsonTextView editor, string title, string name, FrameworkElement format)
    {
        AutomationProperties.SetName(editor, name);
        var pane = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var search = editor.InstallBodySearch(pane);
        var find = Ui.Button(IconKind.Search, "Найти (Ctrl+F)", () =>
        {
            search.Open();
            search.Reactivate();
        });
        IconGlyph.SetIconOnly(find, true);
        AutomationProperties.SetName(find, "Поиск · " + name);
        find.ToolTip = "Найти (Ctrl+F)";
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(format);
        actions.Children.Add(find);
        var header = new DockPanel { Margin = new Thickness(2, 0, 2, 3) };
        Ui.Dock(header, actions, Dock.Right);
        header.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        Ui.Dock(pane, header, Dock.Top);
        var border = new Border { Child = editor, BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BorderBrushProperty, "Line");
        pane.Children.Add(border);
        return pane;
    }

    private static string FormatMetadata(Packet packet, bool isRequest) =>
        string.Join(Environment.NewLine, (isRequest ? new[] { packet.Method + " " + packet.Url } : ["HTTP " + packet.Status])
            .Concat(packet.Headers.Select(header => header.Name + ": " + header.Value)));
}
