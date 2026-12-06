using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class PacketInspector
{
    private ApiCatalogSchema? apiBodySchema;

    private sealed record ApiFieldHint(string Path, string Details);

    internal void SetApiHints(ApiCatalogSchema? schema)
    {
        if (ReferenceEquals(apiBodySchema, schema)) return;
        apiBodySchema = schema;
        BodyTree.Items.Clear();
        treeNeedsRefresh = true;
        RefreshTree();
    }

    private void AddBodyApiHint(ContextMenu menu, ToolTextEditor editor)
    {
        var command = new MenuItem { Header = "Описание поля API", IsVisible = false };
        menu.Items.Add(command);
        ApiFieldHint? field = null;
        int? pointerOffset = null;
        var view = editor.TextArea.TextView;
        editor.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            if (!e.TryGetPosition(view, out var point)) return;
            var position = new Rect(view.Bounds.Size).Contains(point)
                ? view.GetPositionFloor(point + view.ScrollOffset) : null;
            pointerOffset = position is { } location ? editor.Document.GetOffset(location.Location) : -1;
        }, RoutingStrategies.Tunnel);
        editor.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.F10 || e.KeyModifiers != KeyModifiers.Shift) return;
            menu.Open(editor);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        menu.Opening += (_, _) =>
        {
            field = apiBodySchema is { } schema && jsonBody.HasValue
                ? FindApiField(editor.Text, pointerOffset ?? editor.CaretOffset, schema) : null;
            pointerOffset = null;
            command.IsVisible = field != null;
        };
        command.Click += async (_, _) =>
        {
            if (apiBodySchema == null || field is not { } selected || TopLevel.GetTopLevel(editor) is not Window owner) return;
            var dialog = new Window { Title = "Описание поля API", Width = 480, MaxHeight = 480,
                SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var close = ToolEditorUi.Button("Закрыть", () => dialog.Close());
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.IsCancel = close.IsDefault = true;
            var content = new StackPanel { Spacing = 8, Children =
            {
                new SelectableTextBlock { Text = selected.Path, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                new SelectableTextBlock { Text = selected.Details, TextWrapping = TextWrapping.Wrap }
            } };
            var panel = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 10, Margin = new Thickness(14) };
            ToolEditorUi.Add(panel, new ScrollViewer { Content = content }, 0);
            ToolEditorUi.Add(panel, close, 1);
            dialog.Content = panel;
            await dialog.ShowDialog(owner);
        };
    }

    private static ApiFieldHint? FindApiField(string text, int offset, ApiCatalogSchema schema)
    {
        if (offset < 0 || offset >= text.Length) return null;
        int start = text.StartsWith('\uFEFF') ? 1 : 0;
        if (offset < start) return null;
        int target = Encoding.UTF8.GetByteCount(text.AsSpan(start, offset - start));
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text[start..]),
            new JsonReaderOptions { AllowTrailingCommas = jsonOptions.AllowTrailingCommas, MaxDepth = jsonOptions.MaxDepth });
        try { return reader.Read() ? ReadValue(ref reader, schema, "$", null, target) : null; }
        catch (JsonException) { return null; }

        static ApiFieldHint? ReadValue(ref Utf8JsonReader reader, ApiCatalogSchema? field, string path, bool? required, int offset)
        {
            if (reader.TokenStartIndex > offset) return null;
            if (reader.BytesConsumed > offset) return MakeHint(field, path, required);
            if (reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray)) return null;
            if (field == null) { reader.Skip(); return null; }
            int index = 0;
            while (reader.Read() && reader.TokenStartIndex <= offset)
            {
                if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                    return reader.BytesConsumed > offset ? MakeHint(field, path, required) : null;
                ApiFieldHint? hint;
                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    string name = reader.GetString()!;
                    var child = field.Fields.GetValueOrDefault(name);
                    string childPath = ApiCatalogWindow.PropertyPath(path, name);
                    bool needed = field.Required.Contains(name, StringComparer.Ordinal);
                    if (reader.BytesConsumed > offset) return MakeHint(child, childPath, needed);
                    hint = reader.Read() ? ReadValue(ref reader, child, childPath, needed, offset) : null;
                }
                else hint = ReadValue(ref reader, field.Items, $"{path}[{index++}]", null, offset);
                if (hint != null || reader.BytesConsumed > offset) return hint;
            }
            return null;
        }

        static ApiFieldHint? MakeHint(ApiCatalogSchema? field, string path, bool? required) =>
            field != null && ApiHintsText.Field(field, required: required) is { } details ? new(path, details) : null;
    }
}
