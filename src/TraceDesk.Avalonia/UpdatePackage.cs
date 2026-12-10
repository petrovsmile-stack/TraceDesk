using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using TraceDesk.Updates;

namespace TraceDesk.Avalonia;

internal sealed record UpdatePackage(Uri Download, long Size, string Sha256)
{
    internal const long MaxSize = 512 * 1024 * 1024;
}

internal sealed record PreparedUpdate(string Tag, string Stage, string Root, string Executable, UpdateBundle Bundle, string OriginalHash)
{
    internal async Task StartInstallerAsync(string profile)
    {
        using var parent = Process.GetCurrentProcess();
        string ready = Path.Combine(Stage, UpdateBundle.InstallerReadyFile);
        File.Delete(ready);
        var launcher = new ProcessStartInfo(Path.Combine(Stage, Path.GetFileName(Bundle.Updater)))
        {
            WorkingDirectory = Stage, UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var argument in new[] { Root, Executable, Stage, parent.Id.ToString(CultureInfo.InvariantCulture),
                     parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), profile, OriginalHash })
            launcher.ArgumentList.Add(argument);
        using var installer = Process.Start(launcher) ?? throw new IOException("Не удалось запустить установщик обновления.");
        var timer = Stopwatch.StartNew();
        while (!File.Exists(ready))
        {
            if (installer.HasExited) throw new IOException($"Установщик завершился с кодом {installer.ExitCode}.");
            if (timer.Elapsed >= TimeSpan.FromSeconds(20))
            {
                installer.Kill();
                await installer.WaitForExitAsync();
                throw new TimeoutException("Установщик не подтвердил готовность.");
            }
            await Task.Delay(100);
        }
    }

    internal void Discard() => UpdateDownload.DeleteStage(Stage);
}

internal sealed class UpdateDownload(HttpClient http)
{
    internal async Task<PreparedUpdate> PrepareAsync(string tag, UpdatePackage package, UpdateBundle bundle, string root, string executable,
        IProgress<int> progress, CancellationToken cancellationToken)
    {
        bundle.Validate(root, executable, requireComplete: false);
        string originalHash;
        using (var original = File.OpenRead(Path.Combine(root, bundle.AppAssembly)))
            originalHash = Convert.ToHexString(await SHA256.HashDataAsync(original, cancellationToken).ConfigureAwait(false));

        string stage = Path.Combine(Path.GetDirectoryName(root)!, UpdateBundle.StagingPrefix + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        try
        {
            string zip = Path.Combine(stage, "download.zip");
            await DownloadAsync(package, zip, progress, cancellationToken).ConfigureAwait(false);
            await Task.Run(() => Unpack(zip, stage, bundle, executable, cancellationToken), cancellationToken).ConfigureAwait(false);
            File.Delete(zip);

            string updater = Path.Combine(root, bundle.Updater);
            string copiedUpdater = Path.Combine(stage, Path.GetFileName(updater));
            File.Copy(updater, copiedUpdater);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(copiedUpdater, File.GetUnixFileMode(updater));
            cancellationToken.ThrowIfCancellationRequested();
            return new(tag, stage, root, executable, bundle, originalHash);
        }
        catch
        {
            DeleteStage(stage);
            throw;
        }
    }

    private async Task DownloadAsync(UpdatePackage package, string destination, IProgress<int> progress, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var token = timeout.Token;
        using var response = await http.GetAsync(package.Download, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var remote = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int lastProgress = 0;
            int read;
            while ((read = await remote.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > package.Size) throw new InvalidDataException("Размер архива превышает заявленный в релизе.");
                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                int percent = (int)(100 * total / package.Size);
                if (percent == lastProgress) continue;
                lastProgress = percent;
                progress.Report(percent);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }

        if (total != package.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Размер или контрольная сумма архива не совпадает с данными релиза.");
    }

    internal static void Unpack(string zip, string stage, UpdateBundle bundle, string executable, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(zip);
        if (archive.Entries.Count > 10_000) throw new InvalidDataException("Слишком много файлов в архиве обновления.");
        long expandedSize = 0;
        string root = Path.Combine(stage, "new");
        var prefix = bundle.ArchiveRoot + "/";
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            expandedSize += entry.Length;
            if (expandedSize > 2L * 1024 * 1024 * 1024) throw new InvalidDataException("Архив обновления слишком велик после распаковки.");
            if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException("Неожиданная папка в архиве TraceDesk.");

            string relative = entry.FullName[prefix.Length..];
            bool directory = relative.Length == 0 || relative.EndsWith('/');
            if (relative.Length == 0) continue;
            var parts = (directory ? relative[..^1] : relative).Split('/');
            if (parts.Any(part => part.Length == 0 || part is "." or ".." ||
                    part.IndexOfAny(['\\', ':', '\0']) >= 0 || (bundle.IsWindows && part[^1] is ' ' or '.')) ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException("Архив TraceDesk содержит недопустимый путь.");

            string path = Path.Combine(root, Path.Combine(parts));
            if (directory)
            {
                Directory.CreateDirectory(path);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, (UnixFileMode)(entry.ExternalAttributes >> 16 & 0x1FF) | UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        bundle.Validate(root, bundle.Executable);
        bundle.MatchExecutable(root, executable);
    }

    internal static void DeleteStage(string stage)
    {
        try { Directory.Delete(stage, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
