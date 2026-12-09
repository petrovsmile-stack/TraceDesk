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
        ApiJsonField? field = null;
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
                ? ApiJsonField.Find(editor.Text, pointerOffset ?? editor.CaretOffset, schema) : null;
            pointerOffset = null;
            command.IsVisible = field != null && ApiHintsText.Field(field.Schema, required: field.Required) != null;
        };
        command.Click += async (_, _) =>
        {
            if (apiBodySchema == null || field is not { } selected || ApiHintsText.Field(selected.Schema, required: selected.Required) is not { } hint ||
                TopLevel.GetTopLevel(editor) is not Window owner) return;
            var dialog = new Window { Title = "Описание поля API", Width = 480, MaxHeight = 480,
                SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var close = ToolEditorUi.Button("Закрыть", () => dialog.Close());
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.IsCancel = close.IsDefault = true;
            var content = new StackPanel { Spacing = 8, Children =
            {
                new SelectableTextBlock { Text = selected.Path, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                new SelectableTextBlock { Text = hint, TextWrapping = TextWrapping.Wrap }
            } };
            var panel = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 10, Margin = new Thickness(14) };
            ToolEditorUi.Add(panel, new ScrollViewer { Content = content }, 0);
            ToolEditorUi.Add(panel, close, 1);
            dialog.Content = panel;
            await WindowChrome.ShowDialog(dialog, owner, "Help");
        };
    }

}
