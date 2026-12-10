using System.Globalization;

namespace TraceDesk.Core;

internal sealed class WindowsSystemProxy(IUserProxySettings settings) : ISystemProxyPlatform
{
    public string Name => "Windows";
    public bool SupportsLocalhostCapture => true;
    public IReadOnlyList<SystemProxyTarget> Targets() => [new("lan", "Прокси текущего пользователя")];
    public Dictionary<string, string?> Read(string target) => Serialize(settings.Read());
    public Dictionary<string, string?> ForListener(int port) => Serialize(new(3, $"127.0.0.1:{port}", ""));
    public Dictionary<string, string?> ForLocalhostListener(int port) => Serialize(new(3, $"127.0.0.1:{port}", "<-loopback>"));

    public bool TryWrite(string target, Dictionary<string, string?> expected, Dictionary<string, string?> values)
    {
        var current = Read(target);
        if (current.Count != expected.Count || current.Any(pair => !expected.TryGetValue(pair.Key, out var value) || value != pair.Value))
            return false;
        if (!int.TryParse(values["flags"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int flags))
            throw new InvalidDataException("Сохранённое состояние прокси Windows повреждено.");
        settings.Write(new(flags, values["server"] ?? "", values["bypass"] ?? ""));
        return true;
    }

    private static Dictionary<string, string?> Serialize(ProxyProfile profile) => new()
    {
        ["flags"] = profile.Flags.ToString(CultureInfo.InvariantCulture), ["server"] = profile.Server, ["bypass"] = profile.Bypass
    };
}
