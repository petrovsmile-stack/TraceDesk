using System.Windows;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class App : Application
{
    private readonly bool openMain;
    private Mutex? instance;

    public App() : this(true) { }

    internal App(bool openMain) => this.openMain = openMain;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!openMain) return;
        if(e.Args.Contains("--mcp"))
        {
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            _=RunMcp();return;
        }
        instance = new Mutex(true, @"Local\TraceDesk.Desktop", out var created);
        if (!created)
        {
            instance.Dispose();
            instance = null;
            MessageBox.Show("TraceDesk уже запущен в этом сеансе Windows.", "TraceDesk");
            Shutdown();
            return;
        }
        MainWindow window;
        try { window = new MainWindow(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            AppDiagnostics.Error("Не удалось открыть профиль TraceDesk", ex);
            MessageBox.Show("Не удалось открыть профиль TraceDesk. " + ex.Message, "TraceDesk", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        MainWindow = window;
        window.StartMcpJournal();
        window.Show();
        window.ShowFirstRunGuide();
        AppDiagnostics.Ready();
    }

    private async Task RunMcp()
    {
        try { await JournalMcp.RunStdio(); }
        catch (Exception ex)
        {
            AppDiagnostics.Error("Сбой клиента MCP", ex);
            throw;
        }
        finally { Shutdown(); }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}
