using System.IO;
using System.Text.Json;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

internal sealed class ResourceLocation
{
    private const string FolderName = "TraceDesk.resources";
    private static readonly string[] SettingsFiles = ["journal-preferences.json", "https-hosts.json", "journal-columns.json",
        "journal-layout.txt", "hosts-layout.txt", "listener-port.txt", "theme.txt", "duration-colors.json"];
    private sealed record Location(string Active, string? Next);
    private readonly string home;
    private string Pointer => Path.Combine(home, "resource-location.json");
    public string Active { get; private set; }
    public string? Next { get; private set; }
    public string? Warning { get; private set; }

    public ResourceLocation(string homeDirectory)
    {
        home = Path.GetFullPath(homeDirectory);
        Directory.CreateDirectory(home);
        Active = home;
        try
        {
            if (!File.Exists(Pointer)) return;
            var state = JsonSerializer.Deserialize<Location>(File.ReadAllBytes(Pointer)) ?? throw new IOException("Пустой файл расположения ресурсов.");
            if (!Directory.Exists(state.Active)) throw new IOException($"Папка недоступна: {state.Active}");
            Active = state.Active;
            Next = state.Next;
            if (Next == null) return;
            if (!Directory.Exists(Next) || !IsHome(Next) && !Directory.EnumerateFileSystemEntries(Next).Any()) CopyResources(Next);
            else if (!IsHome(Next) && !File.Exists(Path.Combine(Next, "rules.json")))
                throw new IOException($"Папка уже существует и не содержит правил TraceDesk: {Next}");
            _ = new RuleEngine(Next);
            Write(Next, null);
            Active = Next;
            Next = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            AppDiagnostics.Error("Не удалось открыть папку ресурсов TraceDesk", ex);
            Warning = $"Используется папка {Active}. {ex.Message}";
        }
    }

    private bool IsHome(string path) => string.Equals(path, home, StringComparison.OrdinalIgnoreCase);

    public void Select(string parent)
    {
        parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        var target = IsHome(parent) || Path.GetFileName(parent).Equals(FolderName, StringComparison.OrdinalIgnoreCase)
            ? parent : Path.Combine(parent, FolderName);
        if (Directory.Exists(target) && !IsHome(target) && !File.Exists(Path.Combine(target, "rules.json")) && Directory.EnumerateFileSystemEntries(target).Any())
            throw new IOException("В выбранной папке TraceDesk.resources уже есть данные. Выберите другую папку.");
        var next = target.Equals(Active, StringComparison.OrdinalIgnoreCase) ? null : target;
        Write(Active, next);
        Next = next;
    }

    private void Write(string active, string? next)
    {
        var temporary = Pointer + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new Location(active, next)));
            File.Move(temporary, Pointer, true);
        }
        finally { File.Delete(temporary); }
    }

    private void CopyResources(string target)
    {
        var parent = Path.GetDirectoryName(target)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        var staging = Directory.CreateDirectory(Path.Combine(parent, ".tracedesk-" + Guid.NewGuid().ToString("N")));
        try
        {
            foreach (string name in SettingsFiles)
            {
                var source = Path.Combine(Active, name);
                if (File.Exists(source)) File.Copy(source, Path.Combine(staging.FullName, name));
            }
            var config = new RuleEngine(Active).Read();
            var bodies = Directory.CreateDirectory(Path.Combine(staging.FullName, "responses"));
            var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var map in config.Maps.Where(map => !string.IsNullOrEmpty(map.FilePath)))
            {
                if (!copied.TryGetValue(map.FilePath, out var destination))
                {
                    destination = Path.Combine(bodies.FullName, Guid.NewGuid().ToString("N") + ".body");
                    File.Copy(map.FilePath, destination);
                    copied.Add(map.FilePath, destination);
                }
                map.FilePath = destination;
            }
            new RuleEngine(staging.FullName).Save(config);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: false);
            Directory.Move(staging.FullName, target);
        }
        finally { if (Directory.Exists(staging.FullName)) Directory.Delete(staging.FullName, recursive: true); }
    }
}
