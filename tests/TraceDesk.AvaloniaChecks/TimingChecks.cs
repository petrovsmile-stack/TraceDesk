using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class TimingChecks
{
    internal static void Run(string? output)
    {
        var app = (App)Application.Current!;
        var theme = app.CurrentThemeKey;
        var inspector = new PacketInspector();
        inspector.Bind(PacketInspector.BackgroundProperty, new DynamicResourceExtension("Surface"));
        inspector.Configure(true, true);
        var window = new Window { Width = 532, Height = 520, Content = inspector };
        window.Show();
        var rows = inspector.FindControl<StackPanel>("TimingRows")!;
        var tab = inspector.FindControl<TabItem>("TimingTab")!;
        var phases = new TimingSpan[] { new(TimingStage.Proxy, 60), new(TimingStage.Headers, 47450), new(TimingStage.Body, 2100) };
        var connection = new ConnectionTimes(1320, 5740, 12360, false) { Offsets = new(0, 1320, 7060) };
        var detailed = new ExchangeTimings(phases, true, connection) { Request = new(19420, 19800, 47450) };
        var headers = new List<Header>
        {
            new("Server-Timing", "db;dur=8.40;desc=\"Database, read\", app;desc=\"App\";dur=16.2"),
            new("server-timing", "custom;desc=\"Text; with \\\"quotes\\\"\", noDuration, invalid;dur=NaN")
        };
        try
        {
            var metrics = ServerTiming.Parse(headers).ToArray();
            Check(metrics.Length == 5 && metrics[0] is { Description: "Database, read", Milliseconds: 8.4 }
                && metrics[1].Milliseconds == 16.2 && metrics[2].Description == "Text; with \"quotes\""
                && metrics.Skip(2).All(m => m.Milliseconds == null), "quoted and repeated Server-Timing headers");
            headers.Clear();
            headers.Add(new("Server-Timing", "db;dur=8.40;desc=\"Запрос к базе данных\", app;desc=\"Обработка в приложении\";dur=16.2"));
            inspector.Tabs.SelectedItem = tab;
            foreach (var palette in new[] { "Paper", "Signal", "Harbor" })
            {
                app.ApplyTheme(palette);
                window.Width = 532;
                Show(new(phases, false, null));
                Check(Has("Базовые тайминги") && Has("До заголовков ответа") && !Has("Ожидание ответа (TTFB)"), "basic");
                Frame("basic");
                Show(detailed);
                Check(Has("Ожидание ответа (TTFB)") && Has("Отправка запроса") && Has("Поиск адреса (DNS)") &&
                    Has("Защита соединения (TLS)") && Has("Подключение (TCP)") && Has("Загрузка ответа")
                    && !Has("До заголовков ответа") && Has("Запрос к базе данных"), "diagnostic");
                Frame("diagnostic");
                var toggle = rows.Children.OfType<Button>().Single();
                var panel = (StackPanel)rows.Children.Last();
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!panel.IsVisible, "collapse metrics");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(panel.IsVisible, "expand metrics");
                Show(detailed with { Connection = new(null, null, null, true), Request = new(0, 380, 47450) });
                Check(Has("Повторное подключение не потребовалось.") && !Has("Подключение (TCP)"), "reuse");
                Frame("reuse");
                window.Width = 340;
                Show(detailed);
                Frame("narrow");
            }
            Show(new(phases, true, null), false);
            Check(Has("До заголовков ответа") && !Has("Метрики сервера"), "legacy fallback");
            Show(new([new(TimingStage.Map, 0)], false, null), false);
            Check(Has("Локальная подмена"), "zero-length phase");
            Show(null);
            Check(Has("Метрики сервера") && !Has("Этап"), "server metrics without timings");
            inspector.Show(null);
            Check(rows.Children.Count == 0, "selection cleared");
            Console.WriteLine("PASS timing inspector, 3 themes, narrow layout, server metrics, fallback and reuse");
        }
        finally
        {
            window.Close();
            app.ApplyTheme(theme);
        }

        void Show(ExchangeTimings? times, bool server = true)
        {
            inspector.Show(new Exchange
            {
                Request = new() { Url = "https://example.test/items" },
                Response = new() { Status = 200, Headers = server ? headers : [] },
                Timings = times
            });
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        bool Has(string value) => rows.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == value);

        void Frame(string name)
        {
            using var frame = window.CaptureRenderedFrame();
            Check(frame != null && rows.Bounds.Width > 0, "visible inspector");
            if (output == null) return;
            Directory.CreateDirectory(output);
            double bottom = rows.Children.Last().TranslatePoint(new Point(0, rows.Children.Last().Bounds.Height), inspector)!.Value.Y;
            using var image = new RenderTargetBitmap(PixelSize.FromSize(
                new Size(inspector.Bounds.Width, Math.Min(inspector.Bounds.Height, bottom + 12)), 1));
            image.Render(inspector);
            image.Save(Path.Combine(output, $"timings-{app.CurrentThemeKey}-{name}.png"));
        }
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception($"Timing check failed: {reason}");
    }
}
