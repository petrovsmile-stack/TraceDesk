using System.Globalization;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal static class PacketJsonTree
{
    private const int PageSize = 200;

    internal static TreeViewItem Create(string label, JsonElement value, ApiCatalogSchema? schema = null)
    {
        var kind = value.ValueKind;
        int count = kind switch
        {
            JsonValueKind.Object => value.GetPropertyCount(),
            JsonValueKind.Array => value.GetArrayLength(),
            _ => 0
        };
        var (description, color) = kind switch
        {
            JsonValueKind.Object => ($"{{}}  полей: {count:N0}", "Muted"),
            JsonValueKind.Array => ($"[]  элементов: {count:N0}", "Muted"),
            JsonValueKind.String => (value.GetRawText(), "TreeString"),
            JsonValueKind.Null => ("null", "JsonNull"),
            _ => (value.GetRawText(), "TreeScalar")
        };
        var name = new TextBlock { Text = label, Classes = { "mono" } };
        name.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TreeKey"));
        var content = new TextBlock
        {
            Text = description, Classes = { "mono" },
            MaxWidth = 480, TextTrimming = TextTrimming.CharacterEllipsis
        };
        content.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(color));
        var row = ToolEditorUi.Row(name, content);
        string? hint = schema == null ? null : ApiHintsText.Field(schema);
        ToolTip.SetTip(row, $"{label}  {description}" + (hint == null ? "" : "\n" + hint));
        var node = new TreeViewItem { Header = row };
        AutomationProperties.SetName(node, $"{label}  {description}");
        if (hint != null) AutomationProperties.SetHelpText(node, hint);
        if (count == 0) return node;

        var placeholder = new TreeViewItem { Header = "…" };
        node.Items.Add(placeholder);
        node.Expanded += (_, args) =>
        {
            if (args.Source != node || !node.Items.Contains(placeholder)) return;
            node.Items.Clear();
            var children = kind == JsonValueKind.Object
                ? value.EnumerateObject().Select(field => (field.Name, field.Value, schema?.Fields.GetValueOrDefault(field.Name)))
                : value.EnumerateArray().Select((item, index) => ($"[{index.ToString(CultureInfo.InvariantCulture)}]", item, schema?.Items));
            AppendChildren(node, children.GetEnumerator(), count);
        };
        return node;
    }

    private static void AppendChildren(TreeViewItem node, IEnumerator<(string Label, JsonElement Value, ApiCatalogSchema? Schema)> children, int remaining)
    {
        int displayed = Math.Min(remaining, PageSize);
        for (int i = 0; i < displayed && children.MoveNext(); i++)
            node.Items.Add(Create(children.Current.Label, children.Current.Value, children.Current.Schema));
        remaining -= displayed;
        if (remaining == 0) { children.Dispose(); return; }

        var more = new TreeViewItem();
        more.Header = ToolEditorUi.Button($"Показать ещё {Math.Min(remaining, PageSize):N0}", () =>
        {
            node.Items.Remove(more);
            AppendChildren(node, children, remaining);
        });
        node.Items.Add(more);
    }
}
