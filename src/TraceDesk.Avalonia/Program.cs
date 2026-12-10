using Avalonia;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool mcp = args.Contains("--mcp", StringComparer.Ordinal);
        return AppDiagnostics.Run(AppDiagnostics.DefaultDirectory("Avalonia"), () =>
        {
            if (!mcp) return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);

            var profile = ProfileLocation.Resolve(App.LocalDataDirectory, requested: null, migrate: false, out _);
            var directory = AvaloniaResourceLocation.Resolve(profile, apply: false, out _);
            JournalMcp.RunStdio(JournalMcp.AvaloniaPipeName(directory)).GetAwaiter().GetResult();
            return 0;
        }, desktop: !mcp);
    }
}
