using System.Text.Json;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal static class AvaloniaResourceLocation
{
    private const string FolderName = "TraceDesk.Avalonia.resources";
    private static readonly string[] ResourceFiles =
        ["window.json", "theme.txt", "https-hosts.json", "journal-ui.json", "comparison-array-keys.json", "journal-limits.json"];
    private sealed record Location(string Active, string? Pending);

    internal static string Resolve(string profile, bool apply, out string? warning)
    {
        warning = null;
        string active = profile;
        try
        {
            string path = Pointer(profile);
            if (!File.Exists(path)) return profile;
            var location = JsonSerializer.Deserialize<Location>(File.ReadAllText(path)) ?? throw new IOException("Пустой файл расположения ресурсов.");
            if (Directory.Exists(location.Active)) active = location.Active;
            else if (location.Pending == null || !apply) throw new DirectoryNotFoundException(location.Active);
            if (!apply || location.Pending is not { } target) return active;
            if (!Directory.Exists(target) || !Directory.EnumerateFileSystemEntries(target).Any())
                CopyResources(active, target);
            else if (!SamePath(profile, target) && !File.Exists(Path.Combine(target, "rules.json")))
                throw new IOException("В выбранной папке уже есть другие данные.");
            _ = new RuleEngine(target).Read();
            Save(profile, new(target, null));
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            AppDiagnostics.Error("Не удалось открыть папку ресурсов TraceDesk", ex);
            warning = $"Используется папка {active}. {ex.Message}";
            return active;
        }
    }

    internal static void Select(string profile, string active, string parent)
    {
        string target = ValidateTarget(profile, parent);
        Save(profile, new(active, SamePath(target, active) ? null : target));
    }

    internal static string ValidateTarget(string profile, string parent)
    {
        parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        string target = SamePath(parent, profile) || Path.GetFileName(parent) == FolderName ? parent : Path.Combine(parent, FolderName);
        if (Directory.Exists(target) && !SamePath(target, profile) && !File.Exists(Path.Combine(target, "rules.json")) &&
            Directory.EnumerateFileSystemEntries(target).Any()) throw new IOException("Папка ресурсов уже содержит другие данные.");
        return target;
    }

    private static string Pointer(string profile) => Path.Combine(profile, "resource-location.json");
    private static bool SamePath(string left, string right) => left.Equals(right,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static void RebaseProfile(string stage, string previous, string current)
    {
        string pointer = Pointer(stage);
        if (!File.Exists(pointer) ||
            JsonSerializer.Deserialize<Location>(File.ReadAllText(pointer)) is not { Active: not null } location) return;
        string active = ProfileLocation.SamePath(location.Active, previous) ? current : location.Active;
        string? pending = location.Pending != null && ProfileLocation.SamePath(location.Pending, previous) ? current : location.Pending;
        if (active != location.Active || pending != location.Pending)
            Save(stage, new(active, pending));
    }

    private static void Save(string profile, Location location)
    {
        Directory.CreateDirectory(profile);
        string target = Pointer(profile);
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(location)); File.Move(temp, target, true); }
        finally { File.Delete(temp); }
    }

    private static void CopyResources(string active, string target)
    {
        string parent = Path.GetFullPath(Path.GetDirectoryName(target)!);
        string path = Path.Combine(parent, ".tracedesk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            foreach (string file in ResourceFiles)
            {
                string source = Path.Combine(active, file);
                if (File.Exists(source)) File.Copy(source, Path.Combine(path, file));
            }
            var rules = new RuleEngine(active).Read();
            var copied = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var map in rules.Maps.Where(map => !string.IsNullOrEmpty(map.FilePath)))
            {
                if (!copied.TryGetValue(map.FilePath, out var file))
                {
                    file = Path.Combine("responses", Guid.NewGuid().ToString("N") + ".body");
                    Directory.CreateDirectory(Path.Combine(path, "responses"));
                    File.Copy(map.FilePath, Path.Combine(path, file));
                    copied.Add(map.FilePath, file);
                }
                map.FilePath = Path.Combine(target, file);
            }
            new RuleEngine(path).Save(rules);
            if (Directory.Exists(target)) Directory.Delete(target);
            Directory.Move(path, target);
        }
        finally
        {
            if (Directory.Exists(path) && SamePath(Path.GetDirectoryName(Path.GetFullPath(path))!, parent))
                Directory.Delete(path, true);
        }
    }
}
