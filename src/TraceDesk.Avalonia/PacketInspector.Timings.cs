using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class PacketInspector
{
    private bool metricsExpanded = true;

    private void RefreshTimings()
    {
        if (Tabs.SelectedItem != TimingTab) return;
        TimingRows.Children.Clear();
        TimingScroll.Offset = default;
        if (previewExchange is not { } entry) return;
        if (entry.Timings is { } timings)
            ShowPhases(timings);
        else
        {
            TimingRows.Children.Add(TimingText($"Общая длительность · {JournalFormat.ExactDuration(entry.DurationMs)}", bold: true));
            TimingRows.Children.Add(TimingText(entry.IsTunnel ? "Для TLS-туннеля доступна только длительность соединения."
                : "Для этой записи этапы не сохранены.", "Muted"));
        }
        ShowServerMetrics(entry.Response.Headers);
    }

    private void ShowPhases(ExchangeTimings timings)
    {
        long total = timings.Phases.Sum(p => p.Microseconds);
        var mode = new Border
        {
            Child = TimingText(timings.Diagnostic ? "Диагностика соединений" : "Базовые тайминги", "SelectionInk"),
            Padding = new(7, 2), CornerRadius = new(4), HorizontalAlignment = HorizontalAlignment.Right
        };
        mode.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Selection"));
        var summary = new Grid { ColumnDefinitions = new("*,1.25*"), Margin = new(0, 0, 0, 6) };
        var title = TimingText("Всего " + Duration(total), bold: true);
        title.FontSize = 15;
        summary.Children.Add(title);
        Grid.SetColumn(mode, 1);
        summary.Children.Add(mode);
        TimingRows.Children.Add(summary);

        var ruler = new Grid();
        foreach (var (position, value) in new[] { (HorizontalAlignment.Left, "0"),
                     (HorizontalAlignment.Center, Duration(total / 2)), (HorizontalAlignment.Right, Duration(total)) })
        {
            var tick = TimingText(value, "Muted");
            tick.FontSize = 11;
            tick.HorizontalAlignment = position;
            ruler.Children.Add(tick);
            if (position == HorizontalAlignment.Center)
                ruler.SizeChanged += (_, e) => tick.IsVisible = e.NewSize.Width >= 165;
        }
        TimingRows.Children.Add(TimingRow("Этап", ruler, "Время", false, "Muted"));

        long cursor = 0;
        var spans = new List<(TimingStage Stage, long Start, long Length)>();
        foreach (var phase in timings.Phases)
        {
            spans.Add((phase.Stage, cursor, phase.Microseconds));
            cursor += phase.Microseconds;
        }
        var groups = spans.GroupBy(p => p.Stage).ToArray();
        var headers = spans.Find(p => p.Stage == TimingStage.Headers);
        var request = timings.Diagnostic && timings.Request is { } r && r.StartUs >= 0 &&
            r.StartUs <= r.SentUs && r.SentUs <= r.FirstByteUs && r.FirstByteUs <= headers.Length ? r : null;
        var rows = new List<(Grid Row, long Length)>();
        foreach (var group in groups)
        {
            if (group.Key == TimingStage.Headers && timings.Diagnostic)
            {
                ShowConnection(timings.Connection);
                Heading("Запрос и ответ");
                if (request != null)
                {
                    Detail("Отправка запроса", request.StartUs, request.SentUs - request.StartUs, "#0DA3B7",
                        "От первой записи запроса до окончания отправки его заголовков и тела.");
                    Detail("Ожидание ответа (TTFB)", request.SentUs, request.FirstByteUs - request.SentUs, "#119069",
                        "От завершения отправки до первого байта ответа. Включает задержку сети и обработку на сервере.");
                    if (headers.Length - request.FirstByteUs >= 1000)
                        Detail("Получение заголовков", request.FirstByteUs, headers.Length - request.FirstByteUs,
                            "#4E83CE", "От первого байта до получения и разбора заголовков ответа.");
                    continue;
                }
            }

            var (label, color, tip) = group.Key switch
            {
                TimingStage.Proxy => ("Обработка прокси", "#8193AB", "Суммарное время обработки в TraceDesk на разных этапах обмена."),
                TimingStage.RequestScript => ("Скрипт запроса", "#8461CA", "Выполнение скрипта перед отправкой запроса."),
                TimingStage.RequestPause => ("Пауза запроса", "#DC8531", "Ожидание на точке останова запроса."),
                TimingStage.Headers => ("До заголовков ответа", "#245CC1", "Получение соединения, отправка запроса и ожидание заголовков ответа."),
                TimingStage.Body => ("Загрузка ответа", "#4289EF", "Чтение тела ответа. При потоковой передаче включает запись клиенту."),
                TimingStage.Map => ("Локальная подмена", "#8461CA", "Получение ответа из локальной подмены."),
                TimingStage.Delay => ("Задержка ответа", "#DC8531", "Ожидание по правилу задержки ответа."),
                TimingStage.ResponseScript => ("Скрипт ответа", "#8461CA", "Выполнение скрипта ответа."),
                TimingStage.ResponsePause => ("Пауза ответа", "#DC8531", "Ожидание на точке останова ответа."),
                _ => (group.Key.ToString(), "#8193AB", "")
            };
            AddRow(label, group.Sum(p => p.Length), color, tip, group.Select(p => (p.Start, p.Length)).ToArray());
        }
        if (rows.Count > 0 && rows.MaxBy(r => r.Length) is { Length: > 0 } peak)
            foreach (var text in peak.Row.Children.OfType<TextBlock>()) text.FontWeight = FontWeight.SemiBold;
        if (headers == default) return;
        if (request != null && total > 0)
            Note($"Ожидание первого байта ответа заняло {(request.FirstByteUs - request.SentUs) * 100d / total:0}% времени.");
        else if (timings.Diagnostic)
            Note("Отправка и ожидание не измерены отдельно. Показано общее время до заголовков ответа.");
        else
            Note("В этап «До заголовков ответа» входят подключение, отправка запроса и ожидание заголовков. Подробности доступны в режиме диагностики.");

        void Note(string text)
        {
            var note = TimingText(text, "Muted");
            note.Margin = new(0, 5, 0, 0);
            TimingRows.Children.Add(note);
        }

        void Heading(string text)
        {
            var heading = TimingText(text, "Muted", true);
            heading.Margin = new(0, 6, 0, 2);
            TimingRows.Children.Add(heading);
        }

        void ShowConnection(ConnectionTimes? connection)
        {
            if (connection == null)
            {
                Heading("Соединение с сервером · Нет данных");
                return;
            }
            if (connection.AlreadyOpen)
            {
                Heading("Соединение с сервером · Уже открыто");
                TimingRows.Children.Add(TimingText("Повторное подключение не потребовалось.", "Muted"));
                return;
            }
            Heading("Соединение с сервером · Новое");
            if (connection.DnsUs is long dns)
                Detail("Поиск адреса (DNS)", connection.Offsets?.DnsUs, dns, "#8461CA", "Определение IP-адреса по имени сервера.");
            if (connection.TcpUs is long tcp)
                Detail("Подключение (TCP)", connection.Offsets?.TcpUs, tcp, "#DC8531", "Установка TCP-соединения с сервером.");
            if (connection.TlsUs is long tls)
                Detail("Защита соединения (TLS)", connection.Offsets?.TlsUs, tls, "#4E83CE", "От начала согласования TLS до готовности защищённого соединения.");
        }

        void Detail(string name, long? start, long length, string color, string hint) =>
            AddRow(name, length, color, hint, start.HasValue ? [(headers.Start + start.Value, length)] : []);

        void AddRow(string name, long length, string color, string hint, (long, long)[] segments)
        {
            var track = new TimingTrack(total, Brush.Parse(color), segments);
            var row = TimingRow(name, track, Duration(length), true);
            var tip = TimingText(hint);
            tip.MaxWidth = 340;
            ToolTip.SetTip(row, tip);
            AutomationProperties.SetHelpText(row, hint);
            rows.Add((row, length));
            TimingRows.Children.Add(row);
        }
    }

    private static Grid TimingRow(string name, Control center, string value, bool bar, string? ink = null)
    {
        var row = new Grid
        {
            ColumnDefinitions = new("0.75*,1*,Auto"), ColumnSpacing = 8, MinHeight = bar ? 25 : 20,
            Background = Brushes.Transparent
        };
        var duration = TimingText(value, ink);
        duration.MinWidth = 72;
        duration.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(center, 1);
        Grid.SetColumn(duration, 2);
        row.Children.Add(TimingText(name, ink));
        row.Children.Add(center);
        row.Children.Add(duration);
        return row;
    }

    private static TextBlock TimingText(string value, string? resource = null, bool bold = false)
    {
        var text = new TextBlock { Text = value, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        if (bold) text.FontWeight = FontWeight.SemiBold;
        if (resource != null) text.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(resource));
        return text;
    }

    private void ShowServerMetrics(List<Header> headers)
    {
        // Keep unusually large response headers from creating thousands of controls.
        const int limit = 64;
        var metrics = ServerTiming.Parse(headers).Take(limit + 1).ToArray();
        if (metrics.Length == 0) return;
        var panel = new StackPanel { IsVisible = metricsExpanded, Spacing = 4, Margin = new(16, 2, 0, 0) };
        foreach (var metric in metrics.Take(limit))
        {
            var row = new Grid { ColumnDefinitions = new("1*,2*,Auto"), ColumnSpacing = 8 };
            var description = TimingText(metric.Description ?? "", "Muted");
            var value = TimingText(metric.Milliseconds is double ms ? $"{ms:0.00##} мс" : "—");
            Grid.SetColumn(description, 1);
            Grid.SetColumn(value, 2);
            row.Children.Add(TimingText(metric.Name, "Accent"));
            row.Children.Add(description);
            row.Children.Add(value);
            panel.Children.Add(row);
        }
        if (metrics.Length > limit) panel.Children.Add(TimingText("Остальные метрики доступны в заголовках ответа.", "Muted"));
        var arrow = TimingText(metricsExpanded ? "⌄" : "›", "Accent", true);
        var toggle = new Button
        {
            Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(2, 3), MinHeight = 24,
            Content = new WrapPanel { ItemSpacing = 8, Children =
                { arrow, TimingText("Метрики сервера", bold: true), TimingText("Server-Timing", "Muted") } }
        };
        void UpdateName() => AutomationProperties.SetName(toggle, metricsExpanded ? "Скрыть метрики сервера" : "Показать метрики сервера");
        UpdateName();
        toggle.Click += (_, _) =>
        {
            panel.IsVisible = metricsExpanded = !metricsExpanded;
            arrow.Text = metricsExpanded ? "⌄" : "›";
            UpdateName();
        };
        var divider = new Border { Height = 1, Margin = new(0, 9, 0, 4) };
        divider.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Line"));
        TimingRows.Children.Add(divider);
        TimingRows.Children.Add(toggle);
        TimingRows.Children.Add(panel);
    }

    private sealed class TimingTrack(long total, IBrush color, (long Start, long Length)[] segments) : Control
    {
        public override void Render(DrawingContext context)
        {
            double width = Bounds.Width, height = Bounds.Height;
            if (width < 2 || total <= 0) return;
            var grid = new Pen(Brushes.Gray, 1);
            using (context.PushOpacity(0.18))
                for (int i = 0; i <= 4; i++)
                {
                    double x = Math.Round((width - 1) * i / 4) + 0.5;
                    context.DrawLine(grid, new(x, 0), new(x, height));
                }
            foreach (var (start, length) in segments)
            {
                if (length <= 0 || start + length <= 0 || start >= total) continue;
                double left = Math.Clamp(width * start / total, 0, width - 2);
                double right = Math.Clamp(width * (start + length) / total, left + 2, width);
                context.FillRectangle(color, new Rect(left, Math.Round((height - 9) / 2), right - left, 9), 1);
            }
        }
    }

    private static string Duration(long us) => us switch
    {
        < 1000 => $"{us} мкс",
        < 1000000 => $"{us / 1000d:0.00} мс",
        _ => $"{us / 1000000d:0.###} с"
    };
}
