using System.Runtime.InteropServices;

namespace TraceDesk.Updates;

internal sealed record UpdateBundle(string Rid, string ArchiveRoot, string Executable, string Updater, string Runtime)
{
    internal const string StagingPrefix = ".tracedesk-update-";
    internal const string Manifest = ".tracedesk-install-files";
    internal const string ReadyVariable = "TRACEDESK_UPDATE_READY";
    internal const string ProfileVariable = "TRACEDESK_UPDATE_PROFILE";
    internal const string ErrorVariable = "TRACEDESK_UPDATE_ERROR";
    internal const string HelperVariable = "TRACEDESK_UPDATE_HELPER";
    internal const string ReadyFile = "ready";
    internal const string InstallerReadyFile = "installer-ready";

    private const string MacExecutable = "Contents/MacOS/TraceDesk";
    private const string MacUpdater = "Contents/MacOS/TraceDesk.Updater";
    private const string MacRuntime = "Contents/MacOS/libcoreclr.dylib";
    private const string AlternateWindowsExecutable = "TraceDesk.Avalonia.exe";

    internal bool IsWindows => Rid == "win-x64";
    internal string AppAssembly => IsWindows ? "TraceDesk.dll" : "Contents/MacOS/TraceDesk.dll";
    private string ManifestPath => IsWindows ? Manifest : "Contents/Resources/" + Manifest;

    internal static UpdateBundle? Current => (OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture) switch
    {
        (true, _, Architecture.X64) => new("win-x64", "TraceDesk-win-x64", "TraceDesk.exe", "TraceDesk.Updater.exe", "coreclr.dll"),
        (_, true, Architecture.Arm64) => new("osx-arm64", "TraceDesk.app", MacExecutable, MacUpdater, MacRuntime),
        (_, true, Architecture.X64) => new("osx-x64", "TraceDesk.app", MacExecutable, MacUpdater, MacRuntime),
        _ => null
    };

    internal (string Root, string Executable)? Locate(string? processPath)
    {
        if (processPath is null) return null;
        var executable = Path.GetFileName(processPath);
        var folder = Path.GetDirectoryName(processPath)!;
        if (IsWindows)
        {
            if (!IsExecutable(executable)) return null;
            return (folder, executable);
        }

        if (!processPath.EndsWith("/" + Executable, StringComparison.Ordinal)) return null;
        var bundle = processPath[..^(Executable.Length + 1)];
        return bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? (bundle, Executable) : null;
    }

    internal bool IsExecutable(string path) => SamePath(path, Executable) || IsWindows && SamePath(path, AlternateWindowsExecutable);

    internal void MatchExecutable(string root, string executable)
    {
        if (!SamePath(executable, Executable))
            File.Move(Path.Combine(root, Executable), Path.Combine(root, executable));
    }

    internal void Validate(string root, string executable, bool requireComplete = true)
    {
        if (!IsExecutable(executable) || !Directory.Exists(root) || IsLink(root) ||
            !File.Exists(Path.Combine(root, executable)) || !File.Exists(Path.Combine(root, Runtime)) ||
            !File.Exists(Path.Combine(root, Updater)) || !File.Exists(Path.Combine(root, AppAssembly)))
            throw new InvalidDataException("Папка не содержит полную сборку TraceDesk.");

        var owned = File.ReadAllLines(Path.Combine(root, ManifestPath))
            .ToHashSet(IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        owned.Add(ManifestPath);
        if (!owned.Remove(Executable)) throw new InvalidDataException("Повреждён список файлов TraceDesk.");
        owned.Add(executable);
        ValidateContents(root, root, owned);
        if (requireComplete && owned.Count > 0)
            throw new InvalidDataException($"В сборке TraceDesk отсутствует файл «{owned.First()}».");
    }

    private void ValidateContents(string root, string directory, HashSet<string> owned)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Папка TraceDesk содержит ссылку на другой файл или каталог.");
            if ((attributes & FileAttributes.Directory) != 0)
            {
                ValidateContents(root, path, owned);
                continue;
            }
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!owned.Remove(relative) && (IsWindows || relative != "Contents/_CodeSignature/CodeResources"))
                throw new InvalidDataException("В папке программы есть файлы, не входящие в сборку. Установите обновление вручную.");
        }
    }

    internal static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    internal static bool SamePath(string? first, string? second) => string.Equals(first, second,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static bool IsStagingFolder(string path)
    {
        string name = Path.GetFileName(path);
        return name.StartsWith(StagingPrefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(name[StagingPrefix.Length..], "N", out _);
    }

    internal static bool ContainsPath(string root, string path)
    {
        string relative = Path.GetRelativePath(root, Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
