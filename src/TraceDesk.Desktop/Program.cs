using TraceDesk.Core;

namespace TraceDesk.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) =>
        AppDiagnostics.Run(AppDiagnostics.DefaultDirectory("WPF"), () =>
        {
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }, desktop: !args.Contains("--mcp", StringComparer.Ordinal));
}
