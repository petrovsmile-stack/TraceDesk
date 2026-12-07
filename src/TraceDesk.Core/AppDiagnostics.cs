using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace TraceDesk.Core;

internal static class AppDiagnostics
{
    private const int FileLimit = 2 * 1024 * 1024;
    private const int EntryLimit = 16_384;
    private static volatile LogFile? log;
    private static volatile bool ready;

    internal static string? DirectoryPath => log?.DirectoryPath;

    internal static string? DefaultDirectory(string edition)
    {
        string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        return localData.Length == 0 ? null : Path.Combine(localData, "TraceDesk.Diagnostics", edition);
    }

    internal static int Run(string? directory, Func<int> run, bool desktop = true)
    {
        var current = directory == null ? null : new LogFile(directory);
        log = current;
        ready = false;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += OnUnobservedTask;
        try
        {
            if (desktop) current?.Write("INFO", "Запуск TraceDesk");
            return run();
        }
        catch (Exception ex)
        {
            Error(desktop ? (ready ? "Сбой главного потока" : "Ошибка запуска TraceDesk") : "Сбой клиента MCP", ex);
            throw;
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobservedTask;
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
            log = null;
        }
    }

    internal static void Ready()
    {
        ready = true;
        log?.Write("INFO", "Главное окно открыто");
    }

    internal static void Error(string operation, Exception exception) => log?.Write("ERROR", operation, exception);

    private static void OnUnhandled(object sender, UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is Exception exception)
            Error("Необработанное исключение процесса", exception);
    }

    private static void OnUnobservedTask(object? sender, UnobservedTaskExceptionEventArgs args) =>
        Error("Необработанное исключение фоновой задачи", args.Exception);

    private sealed class LogFile(string directory)
    {
        internal string DirectoryPath { get; } = directory;
        private readonly string path = Path.Combine(directory, "tracedesk.log");
        private readonly string mutexName = "TraceDesk.Diagnostics." +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory)));

        internal void Write(string level, string operation, Exception? exception = null)
        {
            try
            {
                string details = exception?.ToString() ?? "";
                if (details.Length > EntryLimit) details = details[..EntryLimit] + "…";
                string entry = $"{DateTimeOffset.UtcNow:O} [{level}] [{Environment.ProcessId}] {operation}";
                if (exception != null) entry += Environment.NewLine + details;
                byte[] bytes = Encoding.UTF8.GetBytes(entry + Environment.NewLine);

                using var mutex = new Mutex(false, mutexName);
                try { if (!mutex.WaitOne(TimeSpan.FromMilliseconds(250))) return; }
                catch (AbandonedMutexException) { }
                try
                {
                    if (OperatingSystem.IsWindows()) Directory.CreateDirectory(DirectoryPath);
                    else Directory.CreateDirectory(DirectoryPath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

                    var current = new FileInfo(path);
                    if (current.Exists && current.Length + bytes.Length > FileLimit)
                        File.Move(path, Path.ChangeExtension(path, ".previous.log"), overwrite: true);

                    var options = new FileStreamOptions
                    {
                        Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.Read | FileShare.Delete
                    };
                    if (!OperatingSystem.IsWindows())
                        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

                    using var stream = new FileStream(path, options);
                    stream.Write(bytes);
                }
                finally { mutex.ReleaseMutex(); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or WaitHandleCannotBeOpenedException)
            {
                // A failed log write must preserve the application's original error handling.
            }
        }
    }
}
