using Avalonia;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("--mcp", StringComparer.Ordinal))
        {
            var directory = AvaloniaResourceLocation.Resolve(App.ProfileDirectory, apply: false, out _);
            JournalMcp.RunStdio(JournalMcp.AvaloniaPipeName(directory)).GetAwaiter().GetResult();
            return;
        }
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
