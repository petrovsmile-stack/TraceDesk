using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class PacketInspector
{
    private void RefreshTimings()
    {
        if (Tabs.SelectedItem != TimingTab) return;
        TimingRows.Children.Clear();
        if (previewExchange is not { } entry) return;
        if (entry.Timings is not { } timings)
        {
            Label($"Общая длительность · {JournalFormat.ExactDuration(entry.DurationMs)}");
            Label(entry.IsTunnel ? "Для TLS-туннеля доступна только длительность соединения."
                : "Для этой записи этапы не сохранены.");
            return;
        }

        long total = timings.Phases.Sum(p => p.Microseconds);
        Label($"Обработка в TraceDesk · {Duration(total)}");
        foreach (var group in timings.Phases.GroupBy(p => p.Stage))
        {
            long length = group.Sum(p => p.Microseconds);
            var row = new Grid { ColumnDefinitions = new("*,2*,Auto"), ColumnSpacing = 8 };
            var title = new TextBlock { Text = group.Key switch
            {
                TimingStage.Proxy => "Обработка прокси", TimingStage.RequestScript => "Скрипт запроса",
                TimingStage.RequestPause => "Пауза запроса", TimingStage.Headers => "До заголовков ответа",
                TimingStage.Body => "Передача тела ответа", TimingStage.Map => "Локальная подмена",
                TimingStage.Delay => "Задержка ответа",
                TimingStage.ResponseScript => "Скрипт ответа", TimingStage.ResponsePause => "Пауза ответа",
                _ => group.Key.ToString()
            }, TextWrapping = TextWrapping.Wrap };
            var bar = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center };
            foreach (var phase in timings.Phases)
            {
                bar.ColumnDefinitions.Add(new ColumnDefinition(phase.Microseconds, GridUnitType.Star));
                if (phase.Stage != group.Key || phase.Microseconds == 0) continue;
                var segment = new Border();
                segment.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Accent"));
                Grid.SetColumn(segment, bar.ColumnDefinitions.Count - 1);
                bar.Children.Add(segment);
            }
            var value = new TextBlock { Text = Duration(length), MinWidth = 72, TextAlignment = TextAlignment.Right };
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(value, 2);
            row.Children.Add(title);
            row.Children.Add(bar);
            row.Children.Add(value);
            TimingRows.Children.Add(row);
        }
        if (!timings.Diagnostic || !timings.Phases.Any(p => p.Stage == TimingStage.Headers)) return;
        if (timings.Connection is not { } c)
        {
            Label("Этапы соединения недоступны для этого запроса.");
            return;
        }
        Label(c.AlreadyOpen ? "Серверное соединение · использовано открытое" : "Серверное соединение · установлено во время запроса");
        if (c.AlreadyOpen) return;
        if (c.DnsUs is long dns) Label("DNS · " + Duration(dns));
        if (c.TcpUs is long tcp) Label("TCP · " + Duration(tcp));
        if (c.TlsUs is long tls) Label("TLS · " + Duration(tls));

        void Label(string text) => TimingRows.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
    }

    private static string Duration(long us) => us switch
    {
        < 1000 => $"{us} мкс",
        < 1000000 => $"{us / 1000d:0.##} мс",
        _ => $"{us / 1000000d:0.###} с"
    };
}
