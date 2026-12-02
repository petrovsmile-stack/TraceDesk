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
            JournalMcp.RunStdio(JournalMcp.AvaloniaPipeName(App.DataDirectory)).GetAwaiter().GetResult();
            return;
        }
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
