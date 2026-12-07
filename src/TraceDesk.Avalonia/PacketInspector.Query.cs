using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class PacketInspector
{
    private ToolTextEditor? queryResult;
    private TextBlock? queryStatus;
    private CancellationTokenSource? activeQuery;
    private Exchange? queryExchange;

    private void SetupJsonQueries()
    {
        var mode = Choices(["JSONPath", "jq", "JMESPath"], "JSONPath", "Язык поиска");
        var expression = Input("$", "Выражение");
        var status = Note();
        var output = new ToolTextEditor("Результат поиска", editable: false);
        var run = Button("Найти", async () => await Search());
        var actions = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 5 };
        Add(actions, mode, 0);
        Add(actions, expression, 0, 1);
        Add(actions, run, 0, 2);
        queryResult = output;
        queryStatus = status;
        output.UseInspectorSearch();
        var grid = new Grid { RowDefinitions = new("Auto,Auto,*"), RowSpacing = 5, Margin = new Thickness(7) };
        Add(grid, actions, 0);
        Add(grid, status, 1);
        Add(grid, output, 2);
        QueryTab.Content = grid;

        mode.SelectionChanged += (_, _) => expression.Text = (string)mode.SelectedItem! switch
        {
            "jq" => ".", "JMESPath" => "@", _ => "$"
        };
        expression.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await Search();
        };

        async Task Search()
        {
            activeQuery?.Cancel();
            output.LoadInspectorText("");
            if (jsonBody is not { } json) { Message(status, bodyIssue ?? "Выберите ответ с JSON."); return; }
            using var request = new CancellationTokenSource();
            activeQuery = request;
            Message(status, "Выполняю поиск…");
            try
            {
                string text = await JsonQueries.RunAsync(json.GetRawText(), (string)mode.SelectedItem!, expression.Text ?? "", request.Token);
                if (request.IsCancellationRequested) return;
                output.LoadInspectorText(text, json: TryReadJson(text, out _));
                Message(status, "");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!request.IsCancellationRequested) Message(status, ex.Message, "Error"); }
            finally { if (ReferenceEquals(activeQuery, request)) activeQuery = null; }
        }
    }

    private void ResetJsonQueries(Exchange? exchange)
    {
        if (ReferenceEquals(queryExchange, exchange)) return;
        queryExchange = exchange;
        activeQuery?.Cancel();
        queryResult?.LoadInspectorText("");
        if (queryStatus != null) Message(queryStatus, "");
    }
}
