using System.Diagnostics;
using TraceDesk.Updates;

namespace TraceDesk.Avalonia;

internal static class UpdateRestart
{
    internal static string? TakeProfile()
    {
        string? profile = Take(UpdateBundle.ProfileVariable);
        return profile is not null && Path.IsPathFullyQualified(profile) && Directory.Exists(profile) ? profile : null;
    }

    internal static string? TakeFailure() => Take(UpdateBundle.ErrorVariable);

    internal static void ConfirmStarted()
    {
        var ready = Take(UpdateBundle.ReadyVariable);
        var helper = Take(UpdateBundle.HelperVariable);
        if (ready is null || Path.GetFileName(ready) != UpdateBundle.ReadyFile ||
            UpdateBundle.Current?.Locate(Environment.ProcessPath) is not { } target ||
            Path.GetDirectoryName(ready) is not { } stage || !UpdateBundle.IsStagingFolder(stage) ||
            !UpdateBundle.SamePath(Path.GetDirectoryName(stage), Path.GetDirectoryName(target.Root)) || !Directory.Exists(stage)) return;

        try
        {
            if (UpdateBundle.IsLink(stage)) return;
            using (File.Open(ready, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
            if (int.TryParse(helper, out int processId)) _ = CleanupAsync(stage, processId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError("Could not acknowledge the TraceDesk update: {0}", ex);
        }
    }

    private static async Task CleanupAsync(string stage, int processId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            using var installer = Process.GetProcessById(processId);
            await installer.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            if (installer.ExitCode != 0) return;
        }
        catch (ArgumentException) { }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { return; }
        if (!Directory.Exists(Path.Combine(stage, "previous")) && !File.Exists(Path.Combine(stage, "error.txt")))
            UpdateDownload.DeleteStage(stage);
    }

    private static string? Take(string key)
    {
        var value = Environment.GetEnvironmentVariable(key);
        if (value is not null) Environment.SetEnvironmentVariable(key, null);
        return value;
    }
}
