using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace TraceDesk.Avalonia;

internal sealed class JsonResultTable : DataGrid
{
    private const int ColumnLimit = 256;
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    protected override Type StyleKeyOverride => typeof(DataGrid);

    internal JsonResultTable()
    {
        AutomationProperties.SetName(this, "Результат преобразования в виде таблицы");
        Classes.Add("jsonResult");
        IsVisible = false;
        AutoGenerateColumns = false;
        IsReadOnly = true;
        HeadersVisibility = DataGridHeadersVisibility.Column;
        CanUserSortColumns = false; // The query controls row order in both views.
        CanUserReorderColumns = false;
        CanUserResizeColumns = true;
        GridLinesVisibility = DataGridGridLinesVisibility.All;
        Bind(BackgroundProperty, new DynamicResourceExtension("Surface"));
        Bind(HorizontalGridLinesBrushProperty, new DynamicResourceExtension("Line"));
        Bind(VerticalGridLinesBrushProperty, new DynamicResourceExtension("Line"));
        Bind(RowHeightProperty, new DynamicResourceExtension("JournalRowHeight"));
        Bind(ColumnHeaderHeightProperty, new DynamicResourceExtension("JournalHeaderHeight"));
    }

    internal readonly record struct Row(int Number, JsonElement Value);
    internal sealed record Field(string Header, string[] Path)
    {
        internal JsonElement Read(JsonElement value)
        {
            foreach (string key in Path)
                if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out value)) return default;
            // In a heterogeneous array the same path can hold an object or a scalar.
            return IsBranch(value) ? default : value;
        }
    }

    internal sealed record Preview(List<Row> Rows, List<Field> Fields, bool Limited)
    {
        internal string Summary => Limited
            ? $"Строк: {Rows.Count:N0}  ·  Показаны первые {Fields.Count} столбцов"
            : $"Строк: {Rows.Count:N0}  ·  Столбцов: {Fields.Count:N0}";
    }

    internal Preview? Current { get; private set; }

    private static bool IsBranch(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && value.GetPropertyCount() != 0;

    internal static Preview Parse(string output, CancellationToken token)
    {
        var rows = new List<Row>();
        var fields = new List<Field>();
        if (output == "Нет совпадений") return new(rows, fields, false);
        var paths = new Dictionary<(int Parent, string Name), int>();
        var leaves = new HashSet<int>();
        var headers = new HashSet<string>(StringComparer.Ordinal) { "№" };
        var path = new List<string>();
        bool limited = false;

        void Collect(JsonElement value, int key)
        {
            if (limited) return;
            if (IsBranch(value))
            {
                foreach (var member in value.EnumerateObject())
                {
                    if (limited) break;
                    string name = member.Name;
                    // Keep a literal projected key such as "a.b" distinct from nested a → b.
                    if (!paths.TryGetValue((key, name), out int child))
                    {
                        child = paths.Count + 1;
                        paths.Add((key, name), child);
                    }
                    path.Add(name);
                    Collect(member.Value, child);
                    path.RemoveAt(path.Count - 1);
                }
            }
            else if (leaves.Add(key))
            {
                if (fields.Count == ColumnLimit) { limited = true; return; }
                string label = path.Count == 0 ? "Значение" : string.Join(".", path);
                string header = label.Length == 0 ? "\"\"" : label;
                for (int i = 2; !headers.Add(header); i++) header = $"{label} ({i})";
                fields.Add(new(header, [.. path]));
            }
        }

        void AddRow(JsonElement item)
        {
            token.ThrowIfCancellationRequested();
            rows.Add(new(rows.Count + 1, item));
            Collect(item, 0);
        }

        // jq can emit several independent JSON values, one per line.
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(output), new JsonReaderOptions { AllowMultipleValues = true });
        var first = JsonElement.ParseValue(ref reader);
        if (reader.Read())
        {
            AddRow(first);
            do { AddRow(JsonElement.ParseValue(ref reader)); } while (reader.Read());
        }
        else if (first.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in first.EnumerateArray()) AddRow(item);
        }
        else AddRow(first);
        return new(rows, fields, limited);
    }

    internal void Reset()
    {
        Current = null;
        ItemsSource = null;
        Columns.Clear();
    }

    internal void Show(Preview preview)
    {
        Current = preview;
        if (preview.Rows.Count == 0) return;
        Columns.Add(new DataGridTemplateColumn
        {
            Header = "№", Width = DataGridLength.Auto, MinWidth = 40,
            CellTemplate = new FuncDataTemplate<Row>((row, _) => Cell(row.Number.ToString(), "Muted", true))
        });
        FrozenColumnCount = 1;
        foreach (var field in preview.Fields)
        {
            Columns.Add(new DataGridTemplateColumn
            {
                Header = field.Header, MinWidth = 68, MaxWidth = 320, Width = DataGridLength.Auto,
                CellTemplate = new FuncDataTemplate<Row>((row, _) => ValueCell(field.Read(row.Value)))
            });
        }
        ItemsSource = preview.Rows;
    }

    private static TextBlock ValueCell(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined => Cell("—", "Muted"),
        JsonValueKind.Null => Cell("null", "JsonNull"),
        JsonValueKind.Number => Cell(value.GetRawText(), "JsonNumber", true),
        JsonValueKind.True or JsonValueKind.False => Cell(value.GetRawText(), "JsonLiteral"),
        JsonValueKind.String => Cell(value.GetString() is { Length: > 0 } text ? text : "\"\"", "Ink"),
        _ => Cell(JsonSerializer.Serialize(value, Compact), "Ink")
    };

    private static TextBlock Cell(string text, string brush, bool numeric = false)
    {
        var cell = new TextBlock
        {
            Text = text, MaxLines = 1,
            TextAlignment = numeric ? TextAlignment.Right : TextAlignment.Left
        };
        cell.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(brush));
        return cell;
    }
}
