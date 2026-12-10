using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal static class ProfileLocation
{
    internal static string Default(string localData) => Path.Combine(localData, "TraceDesk");

    internal static string Resolve(string localData, string? requested, bool migrate, out string? warning)
    {
        warning = null;
        string destination = Default(localData);
        string legacy = Path.Combine(localData, "TraceDesk.Avalonia");
        if (requested != null && !SamePath(requested, legacy)) return requested;
        if (Directory.Exists(destination) || !Directory.Exists(legacy)) return destination;
        if (!migrate) return legacy;

        string stage = Path.Combine(localData, ".tracedesk-profile-" + Guid.NewGuid().ToString("N"));
        try
        {
            string active = ProfileStorage.ExistingDirectory(legacy);
            using var lease = ProfileStorage.OpenLease(active);
            using var rootLease = SamePath(active, legacy) ? null : ProfileStorage.OpenLease(legacy);
            if (Directory.Exists(destination)) return destination;
            CopyProfile(legacy, stage, isRoot: true);
            AvaloniaResourceLocation.RebaseProfile(stage, legacy, destination);
            Directory.Move(stage, destination);
            return destination;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            if (Directory.Exists(destination)) return destination;
            AppDiagnostics.Error("Не удалось перенести профиль TraceDesk", ex);
            warning = $"Не удалось перенести профиль. Используется папка {legacy}. {ex.Message}";
            return legacy;
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppDiagnostics.Error("Не удалось удалить временную папку профиля TraceDesk", ex);
            }
        }
    }

    private static void CopyProfile(string source, string destination, bool isRoot = false)
    {
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Папка профиля содержит ссылку на другой каталог.");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(destination);
        else Directory.CreateDirectory(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (string entry in Directory.EnumerateFileSystemEntries(source))
        {
            string name = Path.GetFileName(entry);
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Папка профиля содержит ссылку «{name}».");
            string target = Path.Combine(destination, name);
            if (attributes.HasFlag(FileAttributes.Directory)) CopyProfile(entry, target, isRoot && name == "profile-storage-v1");
            else if (!isRoot || name is not ("journal.sqlite-shm" or "journal.sqlite.writer.lock" or "mcp.lock" or "system-proxy-recovery.json.lock"))
                File.Copy(entry, target);
        }
    }

    internal static bool SamePath(string first, string second) =>
        string.Equals(Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
