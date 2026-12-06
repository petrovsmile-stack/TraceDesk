using TraceDesk.Core;

internal static class DiagnosticsChecks
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("tracedesk-diagnostics-check-");
        string log = Path.Combine(directory.FullName, "tracedesk.log");
        string previous = Path.Combine(directory.FullName, "tracedesk.previous.log");
        try
        {
            var failure = new IOException("Проверка ошибки запуска");
            try { AppDiagnostics.Run(directory.FullName, () => throw failure); }
            catch (IOException ex) when (ReferenceEquals(ex, failure)) { }

            string startup = File.ReadAllText(log);
            Check(startup.Contains("Ошибка запуска TraceDesk") && startup.Contains(failure.Message) &&
                startup.Contains("TraceDesk.Core.AppDiagnostics.Run"),
                "Startup exception with stack trace");

            AppDiagnostics.Run(directory.FullName, () =>
            {
                AppDiagnostics.Ready();
                Parallel.For(0, 12, index =>
                    AppDiagnostics.Error("Сбой фоновой операции", new IOException($"Проверка {index:D2}")));
                return 0;
            });
            string runtime = File.ReadAllText(log);
            Check(runtime.Contains("Главное окно открыто") &&
                Enumerable.Range(0, 12).All(index => runtime.Contains($"Проверка {index:D2}")),
                "All concurrent errors reach the diagnostic log");

            using (var stream = File.OpenWrite(log)) stream.SetLength(2 * 1024 * 1024);
            AppDiagnostics.Run(directory.FullName, () => 0);
            Check(new FileInfo(previous).Length == 2 * 1024 * 1024 &&
                File.ReadAllText(log).Contains("Запуск TraceDesk"), "Diagnostic log rotation");
            Check(AppDiagnostics.Run(log, () => 42) == 42, "Unavailable log directory leaves launch behavior unchanged");
            Console.WriteLine("Diagnostics checks passed.");
        }
        finally
        {
            File.Delete(previous);
            File.Delete(log);
            directory.Delete();
        }
    }

    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
    }
}
