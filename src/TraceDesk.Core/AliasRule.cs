using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace TraceDesk.Core;

internal sealed class AliasRule
{
    public bool Enabled { get; set; } = true;
    public string Host { get; set; } = "*";
    public string Method { get; set; } = "*";
    public string Path { get; set; } = "/*";
    public string Template { get; set; } = "{method} {last}";
    public AliasRule Copy() => (AliasRule)MemberwiseClone();

    public string? Generate(Exchange entry)
    {
        if (!Enabled || !FileSystemName.MatchesSimpleExpression(Host, entry.Host, true) ||
            !FileSystemName.MatchesSimpleExpression(Method, entry.Request.Method, true) ||
            !FileSystemName.MatchesSimpleExpression(Path, entry.Path, false)) return null;
        var segments = entry.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return Regex.Replace(Template, @"\{(host|method|path|last(?:-[123])?)\}", match => match.Groups[1].Value switch
        {
            "host" => entry.Host, "method" => entry.Request.Method, "path" => entry.Path,
            "last-1" => segments.Length >= 2 ? segments[^2] : "",
            "last-2" => segments.Length >= 3 ? segments[^3] : "",
            "last-3" => segments.Length >= 4 ? segments[^4] : "",
            _ => segments.Length > 0 ? segments[^1] : "/"
        });
    }
}
