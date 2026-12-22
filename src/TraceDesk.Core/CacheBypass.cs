using System.Text.Json;
using System.Text.RegularExpressions;

namespace TraceDesk.Core;

public sealed class CacheRule : Rule
{
    public string Pattern { get; set; } = "";
    public string MatchKind { get; set; } = "Exact";

    internal void Validate()
    {
        if (Method is not ("ANY" or "GET" or "HEAD") || string.IsNullOrWhiteSpace(Pattern))
            throw new ArgumentException("Выберите метод и укажите хост или URL.");
        switch (MatchKind)
        {
            case "Host": Pattern = TraceSession.NormalizeInspectHost(Pattern); break;
            case "Exact":
                if (!Uri.TryCreate(Pattern, UriKind.Absolute, out var address) ||
                    address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0 ||
                    address.Fragment.Length != 0 || Pattern.Any(char.IsWhiteSpace))
                    throw new ArgumentException("Укажите полный URL, включая http:// или https://, без фрагмента #.");
                break;
            case "Mask": break;
            case "Regex": _ = new Regex(Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); break;
            default: throw new ArgumentException("Неизвестный режим сопоставления URL.");
        }
    }
}

public sealed class CacheBypass
{
    public bool Enabled { get; set; }
    public bool AllHosts { get; set; } = true;
    public List<CacheRule> Rules { get; set; } = [];

    internal void ReadLegacyAddresses(JsonElement settings)
    {
        if (settings.TryGetProperty(nameof(Rules), out _)) return;
        if (settings.TryGetProperty("Hosts", out var hosts))
            foreach (var host in hosts.EnumerateArray())
                Rules.Add(new() { Name = host.GetString()!, Pattern = host.GetString()!, MatchKind = "Host" });
        if (settings.TryGetProperty("Requests", out var requests))
            foreach (var request in requests.EnumerateArray())
            {
                string url = request.GetProperty("Url").GetString()!;
                string method = request.GetProperty("Method").GetString()!;
                Rules.Add(new() { Name = method + " " + url, Method = method, Pattern = url });
            }
    }

    internal bool Matches(Packet request, Action<string> note)
    {
        // Conditional headers on writes can be preconditions that prevent lost updates.
        if (!Enabled || request.Method is not ("GET" or "HEAD")) return false;
        if (AllHosts) return true;
        string? host = null;
        foreach (var rule in Rules)
        {
            if (!rule.MatchesMethod(request.Method)) continue;
            if (rule.MatchKind == "Host")
            {
                host ??= new Uri(request.Url).IdnHost;
                if (rule.Pattern.Equals(host, StringComparison.OrdinalIgnoreCase)) return true;
                continue;
            }
            try { if (UrlMatcher.Matches(request.Url, rule.Pattern, rule.MatchKind)) return true; }
            catch (RegexMatchTimeoutException) { note("Тайм-аут сопоставления: " + rule.Name); }
        }
        return false;
    }

    internal static void PrepareRequest(Packet request)
    {
        request.Headers.RemoveAll(h => h.Name.Equals("If-None-Match", StringComparison.OrdinalIgnoreCase) ||
            h.Name.Equals("If-Modified-Since", StringComparison.OrdinalIgnoreCase));
        SetCacheControl(request, "no-cache, no-store");
    }

    internal static void PreventStorage(Packet response) => SetCacheControl(response, "no-store");

    private static void SetCacheControl(Packet packet, string value)
    {
        packet.Headers.RemoveAll(h => h.Name.Equals("Cache-Control", StringComparison.OrdinalIgnoreCase));
        packet.Headers.Add(new("Cache-Control", value));
    }
}
