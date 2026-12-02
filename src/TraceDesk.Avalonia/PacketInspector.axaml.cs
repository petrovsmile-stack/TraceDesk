using Avalonia.Controls;
using Avalonia.Media;
using System.Net;
using System.Text.Json;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class PacketInspector : UserControl
{
    private static readonly JsonSerializerOptions prettyJson = new() { WriteIndented = true };
    private static readonly string newline = Environment.NewLine;
    private bool response;

    public PacketInspector() => InitializeComponent();

    internal void Configure(bool isResponse)
    {
        response = isResponse;
        Caption.Text = response ? "Ответ" : "Запрос";
        if (response)
        {
            Tabs.Items.Remove(ParametersTab);
            Tabs.SelectedIndex = 1;
        }
    }

    internal void SetWrap(bool wrap)
    {
        foreach (var editor in new[] { Headers, Parameters, Body, Raw })
            editor.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    internal void Show(Exchange? exchange)
    {
        if (exchange is null)
        {
            Headers.Text = Parameters.Text = Body.Text = Raw.Text = "";
            return;
        }

        var packet = response ? exchange.Response : exchange.Request;
        Headers.Text = string.Join(newline, packet.Headers.Select(h => $"{h.Name}: {h.Value}"));
        if (!response && Uri.TryCreate(packet.Url, UriKind.Absolute, out var url))
            Parameters.Text = string.Join(newline, url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2))
                .Select(parts => $"{WebUtility.UrlDecode(parts[0])} = {WebUtility.UrlDecode(parts.ElementAtOrDefault(1) ?? "")}"));
        else Parameters.Text = "";

        if (exchange.IsTunnel)
        {
            Body.Text = Raw.Text = "Содержимое скрыто TLS-туннелем.";
            return;
        }

        byte[] bytes = packet.Body;
        bool truncated = (response ? exchange.ResponseBytes : exchange.RequestBytes) > bytes.Length;
        string text = System.Text.Unicode.Utf8.IsValid(bytes) ? packet.Text : "Base64: " + Convert.ToBase64String(bytes);
        string warning = truncated ? "Тело усечено лимитом журнала." + newline : "";
        Body.Text = warning + PrettyBody(text);
        string firstLine = response ? $"{packet.HttpVersion} {packet.Status} {packet.StatusText}".TrimEnd()
            : $"{packet.Method} {packet.Url} {packet.HttpVersion}";
        Raw.Text = firstLine + newline + Headers.Text + newline + newline + warning + text;
    }

    private static string PrettyBody(string text)
    {
        if (text.AsSpan().TrimStart() is not ['{' or '[', ..]) return text;
        try
        {
            using var document = JsonDocument.Parse(text);
            return JsonSerializer.Serialize(document.RootElement, prettyJson);
        }
        catch (JsonException) { return text; }
    }
}
