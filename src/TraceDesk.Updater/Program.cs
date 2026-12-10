using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace TraceDesk.Updates;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args is not [var root, var executable, var stage, var pid, var startTime, var profile, var originalHash] ||
            UpdateBundle.Current is not { } bundle || !bundle.IsExecutable(executable) ||
            !Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(stage) ||
            !UpdateBundle.SamePath(Path.GetFullPath(stage), stage) || !UpdateBundle.SamePath(Path.GetFullPath(root), root) ||
            !UpdateBundle.IsStagingFolder(stage) || !UpdateBundle.SamePath(Path.GetDirectoryName(root), Path.GetDirectoryName(stage)) ||
            !UpdateBundle.SamePath(Path.GetDirectoryName(Environment.ProcessPath), stage) || UpdateBundle.IsLink(stage) ||
            !int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out int parentId) ||
            !long.TryParse(startTime, NumberStyles.None, CultureInfo.InvariantCulture, out long parentStart)) return 1;

        bool canRestart = false;
        try
        {
            using (File.Open(Path.Combine(stage, UpdateBundle.InstallerReadyFile), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
            await WaitForParent(parentId, parentStart);
            using var installLock = File.Open(root + ".update.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            canRestart = true;
            bundle.Validate(root, executable, requireComplete: false);
            bundle.Validate(Path.Combine(stage, "new"), executable);
            if (!MatchesOriginal(root, bundle, originalHash))
                throw new InvalidOperationException("Версия TraceDesk уже изменилась.");

            await ReplaceAsync(root, stage, () => StartAndConfirmAsync(root, executable, stage, profile));
            return 0;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(stage, "error.txt"), ex.ToString()); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            if (canRestart && File.Exists(Path.Combine(root, executable)) && MatchesOriginal(root, bundle, originalHash))
            {
                var launch = LaunchInfo(root, executable, profile);
                launch.Environment[UpdateBundle.ErrorVariable] = Path.Combine(stage, "error.txt");
                try { using var restored = Process.Start(launch); }
                catch (Exception restartError) { Console.Error.WriteLine(restartError); }
            }
            return 1;
        }
    }

    private static bool MatchesOriginal(string root, UpdateBundle bundle, string originalHash)
    {
        try
        {
            using var original = File.OpenRead(Path.Combine(root, bundle.AppAssembly));
            return Convert.ToHexString(SHA256.HashData(original)).Equals(originalHash, StringComparison.Ordinal);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static async Task ReplaceAsync(string root, string stage, Func<Task> confirm)
    {
        string previous = Path.Combine(stage, "previous");
        Directory.Move(root, previous);
        try
        {
            Directory.Move(Path.Combine(stage, "new"), root);
            await confirm();
        }
        catch
        {
            if (Directory.Exists(root)) Directory.Move(root, Path.Combine(stage, "failed"));
            Directory.Move(previous, root);
            throw;
        }

        try { Directory.Delete(previous, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static ProcessStartInfo LaunchInfo(string root, string executable, string profile)
    {
        var path = Path.Combine(root, executable);
        var launch = new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false };
        launch.Environment[UpdateBundle.ProfileVariable] = profile;
        return launch;
    }

    private static async Task StartAndConfirmAsync(string root, string executable, string stage, string profile)
    {
        var launch = LaunchInfo(root, executable, profile);
        string ready = Path.Combine(stage, UpdateBundle.ReadyFile);
        launch.Environment[UpdateBundle.ReadyVariable] = ready;
        launch.Environment[UpdateBundle.HelperVariable] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        using var updated = Process.Start(launch) ?? throw new IOException("Не удалось запустить новую версию TraceDesk.");

        var timer = Stopwatch.StartNew();
        while (!File.Exists(ready))
        {
            if (updated.HasExited) throw new IOException($"Новая версия TraceDesk завершилась с кодом {updated.ExitCode}.");
            if (timer.Elapsed >= TimeSpan.FromSeconds(60))
            {
                updated.Kill();
                await updated.WaitForExitAsync();
                throw new TimeoutException("Новая версия TraceDesk не подтвердила запуск.");
            }
            await Task.Delay(150);
        }
    }

    private static async Task WaitForParent(int pid, long startTime)
    {
        Process parent;
        try { parent = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }
        using (parent)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
        {
            try { if (parent.StartTime.ToUniversalTime().Ticks != startTime) return; }
            catch (InvalidOperationException) when (parent.HasExited) { return; }
            await parent.WaitForExitAsync(timeout.Token);
        }
    }
}
