using System.Text.RegularExpressions;

namespace TraceDesk.Core;

internal enum ApiCatalogMatchKind { NotApplicable, Missing, Ambiguous, Found }
internal sealed record ApiCatalogMatch(ApiCatalogMatchKind Kind, string Signature, ApiCatalogMethod? Method = null);

internal static class ApiCatalogMatcher
{
    private static readonly Regex TemplateParameter = new(@"\{([^{}]+)\}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static ApiCatalogMatch Find(IEnumerable<ApiCatalogDocument> documents, string method, string url)
    {
        if (string.IsNullOrWhiteSpace(method) || method.Equals("ANY", StringComparison.OrdinalIgnoreCase) || method == "*" ||
            !Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
            return new(ApiCatalogMatchKind.NotApplicable, "");
        string signature = $"{method.ToUpperInvariant()} {address.AbsolutePath}";
        var matches = new List<ApiCatalogMethod>();
        int best = 0;
        string[] actual = Segments(address.AbsolutePath);
        foreach (var document in documents)
        {
            var prefixes = ServerPrefixes(document.Api, address).ToArray();
            bool bound = prefixes.Length != 0;
            if (!bound && document.Api.Host == null)
                prefixes = UnboundPrefixes(document.Api);
            if (prefixes.Length == 0) continue;
            foreach (var operation in document.Methods)
            {
                if (!operation.Method.Equals(method, StringComparison.OrdinalIgnoreCase)) continue;
                bool isExact = !TemplateParameter.IsMatch(operation.Path);
                int rank = (bound ? 3 : 1) + (isExact ? 1 : 0);
                if (rank < best) continue;
                string[] expected = operation.Path[1..].Split('/');
                if (!prefixes.Any(prefix => MatchesPath(prefix, expected, actual))) continue;
                if (rank > best) { matches.Clear(); best = rank; }
                matches.Add(operation);
            }
        }
        return matches.Count switch
        {
            0 => new(ApiCatalogMatchKind.Missing, signature),
            1 => new(ApiCatalogMatchKind.Found, signature, matches[0]),
            _ => new(ApiCatalogMatchKind.Ambiguous, signature)
        };
    }

    internal static ApiCatalogSchema? Body(ApiCatalogMethod? method, bool response, int status, string? contentType)
    {
        if (method == null) return null;
        if (!response) return Media(method.RequestBody?.Content, contentType);
        var descriptor = method.Responses.FirstOrDefault(row => row.Code == status.ToString(System.Globalization.CultureInfo.InvariantCulture)) ??
            method.Responses.FirstOrDefault(row => status is >= 100 and < 600 && row.Code == $"{status / 100}XX") ??
            method.Responses.FirstOrDefault(row => row.Code == "default");
        return Media(descriptor?.Content, contentType);
    }

    private static ApiCatalogSchema? Media(Dictionary<string, ApiCatalogSchema?>? content, string? contentType)
    {
        if (content == null || content.Count == 0) return null;
        string? actual = contentType?.Split(';', 2)[0].Trim();
        if (string.IsNullOrEmpty(actual)) return content.Count == 1 ? content.Values.Single() : null;
        var media = content.FirstOrDefault(pair => pair.Key.Equals(actual, StringComparison.OrdinalIgnoreCase));
        if (media.Key != null) return media.Value;
        string family = actual.Split('/', 2)[0] + "/*";
        media = content.FirstOrDefault(pair => pair.Key.Equals(family, StringComparison.OrdinalIgnoreCase));
        return media.Key != null ? media.Value : content.GetValueOrDefault("*/*");
    }

    private static IEnumerable<string[]> ServerPrefixes(ApiCatalogApi api, Uri actual)
    {
        if (api.Servers.Length != 0)
        {
            foreach (var server in api.Servers)
                foreach (string value in Expand(server))
                {
                    if (value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal) && NativeAddress(api.Host, actual) is { } native)
                    {
                        if (Uri.TryCreate(native, value, out var relative) && SameServer(relative, actual, comparePort: false))
                            yield return Prefix(relative.AbsolutePath);
                    }
                    else if (Uri.TryCreate(value, UriKind.Absolute, out var address) && SameServer(address, actual, comparePort: true))
                        yield return Prefix(address.AbsolutePath);
                }
        }
        else if (NativeAddress(api.Host, actual) is { } native)
            yield return Prefix(native.AbsolutePath);
    }

    private static string[][] UnboundPrefixes(ApiCatalogApi api)
    {
        if (api.Servers.Length == 0) return [[]];
        var urls = api.Servers.SelectMany(Expand).ToArray();
        if (urls.Length == 0 || urls.Any(url => url.StartsWith("//", StringComparison.Ordinal) ||
            (Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme is "http" or "https"))) return [];
        return urls.Select(url => Uri.TryCreate(UnboundBase, url, out var relative) && relative.Host == UnboundBase.Host
            ? Prefix(relative.AbsolutePath) : null).OfType<string[]>().ToArray();
    }

    private static readonly Uri UnboundBase = new("https://catalog.invalid/");

    private static IEnumerable<string> Expand(ApiCatalogServer server)
    {
        IEnumerable<string> addresses = [server.Url];
        foreach (string key in TemplateParameter.Matches(server.Url).Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal))
        {
            if (!server.Variables.TryGetValue(key, out var variable)) return [];
            var choices = variable.Values.Length == 0 ? [variable.Default] : variable.Values;
            addresses = addresses.SelectMany(address => choices.Select(value => address.Replace("{" + key + "}", value, StringComparison.Ordinal))).Take(256).ToArray();
        }
        return addresses;
    }

    private static Uri? NativeAddress(string? host, Uri actual)
    {
        if (host == null) return null;
        bool hasScheme = host.Contains("://", StringComparison.Ordinal);
        if (!Uri.TryCreate(hasScheme ? host : $"{actual.Scheme}://{host}", UriKind.Absolute, out var address)) return null;
        var authority = host.Split('/', 2)[0];
        int bracket = authority.LastIndexOf(']');
        bool hasPort = (bracket < 0 ? authority : authority[(bracket + 1)..]).Contains(':');
        return SameServer(address, actual, hasScheme || hasPort) ? address : null;
    }

    private static bool SameServer(Uri defined, Uri actual, bool comparePort) => defined.Scheme == actual.Scheme &&
        defined.IdnHost.Equals(actual.IdnHost, StringComparison.OrdinalIgnoreCase) && (!comparePort || defined.Port == actual.Port);

    private static string[] Prefix(string path) => path.TrimEnd('/') is { Length: > 0 } trimmed ? Segments(trimmed) : [];
    private static string[] Segments(string path) => path[1..].Split('/').Select(Uri.UnescapeDataString).ToArray();

    private static bool MatchesPath(string[] prefix, string[] expected, string[] actual)
    {
        if (actual.Length != expected.Length + prefix.Length) return false;
        if (!actual.Take(prefix.Length).SequenceEqual(prefix, StringComparer.Ordinal)) return false;
        for (int i = 0; i < expected.Length; i++)
        {
            string segment = expected[i], value = actual[prefix.Length + i];
            var placeholders = TemplateParameter.Matches(segment);
            if (placeholders.Count == 0) { if (Uri.UnescapeDataString(segment) != value) return false; continue; }
            string pattern = "\\A";
            int position = 0;
            foreach (Match placeholder in placeholders)
            {
                pattern += Regex.Escape(Uri.UnescapeDataString(segment[position..placeholder.Index])) + ".+";
                position = placeholder.Index + placeholder.Length;
            }
            pattern += Regex.Escape(Uri.UnescapeDataString(segment[position..])) + "\\z";
            if (!Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)) return false;
        }
        return true;
    }
}
