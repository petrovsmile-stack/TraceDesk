using System.Text.Json;
using System.Text.Json.Serialization;

namespace TraceDesk.Core;

internal sealed record McpRequest(string Name, JsonElement Arguments);
internal sealed record McpReply(bool IsError, JsonElement Data)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    internal static McpReply Success(object value) => new(false, JsonSerializer.SerializeToElement(value, Json));
    internal static McpReply Error(string message) => new(true, JsonSerializer.SerializeToElement(new { message }, Json));
}

internal sealed record McpTool(string Name, string Description, McpTool.Schema InputSchema)
{
    internal sealed record Schema(Dictionary<string, object> Properties, string[] Required)
    {
        public string Type => "object";
        public bool AdditionalProperties => false;
    }

    private static McpTool Tool(string name, string description, params string[] fields)
    {
        var properties = new Dictionary<string, object>();
        var required = new List<string>();
        foreach (var field in fields)
        {
            var pair = field.TrimEnd('!').Split(':', 2);
            properties.Add(pair[0], pair[0] == "headers"
                ? new { type = "array", items = new { type = "object", properties = new { name = new { type = "string" }, value = new { type = "string" } },
                    required = new[] { "name", "value" }, additionalProperties = false } }
                : (object)new { type = pair.Length == 2 ? pair[1] : "string" });
            if (field.EndsWith('!')) required.Add(pair[0]);
        }
        return new(name, description, new(properties, [.. required]));
    }

    private static readonly string[] RequestFields = ["url", "method", "headers:array", "body", "bodyBase64"];
    private static readonly string[] RuleFields = ["name", "method", "host", "path", "stage", "pattern", "matchKind",
        "format", "proxymanCode", "requestCode", "responseCode", "status:integer", "delayMs:integer", "headers:array", "body", "bodyBase64"];
    internal static readonly McpTool[] All =
    [
        Tool("journal_summary", "Last 100 journal entries with metadata."),
        Tool("journal_find", "Search full URLs, host, method, status and UTC time. Returns newest first. Page using nextBeforeId.",
            "url", "host", "method", "status:integer", "since", "until", "beforeId:integer", "limit:integer"),
        Tool("journal_get", "Read exchange metadata and both sets of headers by ID. Sensitive headers require permission in TraceDesk.", "id:integer!", "includeSensitive:boolean"),
        Tool("journal_body", "Read saved request or response body in byte pages. side=request/response. format=auto/base64. Use nextOffset for the next page.",
            "id:integer!", "side", "offset:integer", "limitBytes:integer", "format"),
        Tool("journal_raw", "Read the HTTP head and a page of the saved body. side=request/response. Returns whether the head was captured or reconstructed.",
            "id:integer!", "side", "offset:integer", "limitBytes:integer", "format", "includeSensitive:boolean"),
        Tool("journal_websocket", "Read saved WebSocket messages in pages. Indexes are relative to the retained history.", "id:integer!", "offset:integer", "limit:integer"),
        Tool("draft_list", "List request drafts in this TraceDesk session."),
        Tool("draft_create", "Create a request draft from exchangeId or specify a URL. Header items have name and value. Use body or bodyBase64.", ["exchangeId:integer", .. RequestFields]),
        Tool("draft_get", "Read a draft by ID.", "id!", "includeSensitive:boolean"),
        Tool("draft_body", "Read draft body in byte pages.", "id!", "offset:integer", "limitBytes:integer", "format"),
        Tool("draft_update", "Patch a draft. Omitted fields keep their current values.", ["id!", .. RequestFields]),
        Tool("draft_delete", "Delete a draft by ID.", "id!"),
        Tool("draft_send", "Send one request to a loopback test server. Returns a send ID. Requires permission in TraceDesk.", "id!"),
        Tool("draft_send_status", "Check a send ID and get the resulting exchange ID.", "id!"),
        Tool("rules_list", "List rules. kind is script, breakpoint, map or delay. Returns a configuration revision.", "kind!"),
        Tool("rule_get", "Read a rule by ID and get its revision. kind is script, breakpoint, map or delay.", "kind!", "id!", "includeSensitive:boolean"),
        Tool("rule_map_body", "Read the managed body of a local map in byte pages.", "id!", "offset:integer", "limitBytes:integer", "format"),
        Tool("rule_create", "Create a disabled rule. kind is script, breakpoint, map or delay. Delay rules use delayMs on real upstream responses. Breakpoint stage is Request, Response or Both. URL matchKind is Exact, Mask or Regex.", ["kind!", .. RuleFields]),
        Tool("rule_update", "Patch a rule by kind and ID, using the revision from rules_list or rule_get.", ["kind!", "id!", "revision!", .. RuleFields]),
        Tool("rule_enable", "Enable or disable a rule. Enabling requires permission and an exact loopback target.", "kind!", "id!", "revision!", "enabled:boolean!"),
        Tool("rule_delete", "Delete a rule by kind, ID and current revision.", "kind!", "id!", "revision!"),
        Tool("script_validate", "Check JavaScript syntax without running it. Use TraceDesk for requestCode/responseCode or JavaScriptHooks for Proxyman-compatible proxymanCode.", "format", "proxymanCode", "requestCode", "responseCode"),
        Tool("pause_list", "List exchanges waiting at breakpoints."),
        Tool("pause_get", "Read the paused message and its saved body in pages.", "id!", "offset:integer", "limitBytes:integer", "format", "includeSensitive:boolean"),
        Tool("pause_continue", "Continue a paused loopback exchange, optionally editing the message. Requires permission in TraceDesk.",
            "id!", "url", "method", "status:integer", "headers:array", "body", "bodyBase64"),
        Tool("pause_cancel", "Cancel a paused loopback exchange. Requires permission in TraceDesk.", "id!")
    ];
}
