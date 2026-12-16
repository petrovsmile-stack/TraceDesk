using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using static TraceDesk.Avalonia.ToolEditorUi;
using static TraceDesk.Avalonia.MethodSeries;

namespace TraceDesk.Avalonia;

internal sealed class MethodSummaryView : Grid
{
    private enum SortBy { Address, Calls, Interval, Duration, Errors }
    private readonly TextBlock caption = Note();
    private readonly Grid header = new() { MinHeight = 36 };
    private readonly ListBox list = new() { AutoScrollToSelectedItem = false, Padding = new Thickness(0), BorderThickness = new Thickness(0) };
    private readonly Border details = new() { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 8) };
    private readonly ScrollViewer detailScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBlock empty = Note("В выборке нет HTTP-запросов.");
    private readonly Button tableButton, timelineButton;
    private readonly Border activeMode = new()
    {
        Height = 2, Margin = new(10, 0), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom
    };
    private bool timeline = true, updating, compact;
    private SortBy sort = SortBy.Calls;
    private bool ascending;
    private string? selectedKey;
    private int peak, total;
    private MethodAxis axis;
    private IReadOnlyList<MethodSeries>? snapshot;

    internal Control Toolbar { get; }
    internal MethodSeries? Selected => list.SelectedItem as MethodSeries;
    internal IReadOnlyList<MethodSeries> Rows { get; private set; } = [];
    internal event Action? SelectionChanged;
    internal event Action? OpenRequested;
    internal void FocusList() => list.Focus();

    internal MethodSummaryView()
    {
        var toolbar = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        caption.TextWrapping = TextWrapping.NoWrap;
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        tableButton = ModeButton("Таблица", "Journal", false);
        timelineButton = ModeButton("Шкала", "Timeline", true);
        var modes = new Grid { ColumnDefinitions = new("Auto,1,Auto") };
        var divider = new Border();
        divider.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Line"));
        activeMode.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Accent"));
        Add(modes, tableButton, 0);
        Add(modes, divider, 0, 1);
        Add(modes, timelineButton, 0, 2);
        Add(modes, activeMode, 0);
        var frame = new Border { CornerRadius = new(5), BorderThickness = new(1), Child = modes, VerticalAlignment = VerticalAlignment.Center };
        frame.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Surface"));
        frame.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Line"));
        Add(toolbar, caption, 0);
        Add(toolbar, frame, 0, 1);
        Toolbar = toolbar;

        RowDefinitions = new("Auto,*,Auto");
        ClipToBounds = true;
        header.Bind(BackgroundProperty, new DynamicResourceExtension("SurfaceAlt"));
        Add(this, header, 0);
        AutomationProperties.SetName(list, "Методы");
        list.Bind(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("Surface"));
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.Styles.Add(new Style(s => s.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Stretch),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                new Setter(MarginProperty, new Thickness(0)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(0))
            }
        });
        list.Styles.Add(new Style(s => s.OfType<ListBoxItem>().Class(":selected").Descendant().OfType<Border>().Class("methodRow"))
        {
            Setters =
            {
                new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Selection")),
                new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Accent"))
            }
        });
        list.SelectionChanged += (_, _) => { if (!updating) SelectCurrent(); };
        list.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null) OpenRequested?.Invoke();
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Selected == null) return;
            e.Handled = true;
            OpenRequested?.Invoke();
        };
        Add(this, list, 1);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        Add(this, empty, 1);
        details.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Line"));
        details.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Canvas"));
        details.Child = detailScroll;
        Add(this, details, 2);
        SizeChanged += (_, e) =>
        {
            // In a short workspace, reserve enough room for at least one selectable row.
            details.MaxHeight = Math.Max(0, e.NewSize.Height - header.Bounds.Height - 42);
            bool shortView = e.NewSize.Height < 191;
            if (compact == shortView) return;
            compact = shortView;
            details.Padding = compact ? new(12, 4) : new(12, 8);
            ShowDetails();
        };
        SetMode(true);
    }

    private Button ModeButton(string text, string icon, bool scale)
    {
        var button = Button(text, () => { if (timeline != scale) SetMode(scale); }, icon: icon);
        button.Classes.Add("workspaceTab");
        button.MinWidth = 94;
        button.MinHeight = 30;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.CornerRadius = scale ? new(0, 5, 5, 0) : new(5, 0, 0, 5);
        button.BorderThickness = new(0);
        button.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right)) return;
            e.Handled = true;
            SetMode(e.Key == Key.Right);
            (timeline ? timelineButton : tableButton).Focus(NavigationMethod.Directional);
        };
        return button;
    }

    private void SetMode(bool scale)
    {
        timeline = scale;
        SetColumn(activeMode, scale ? 2 : 0);
        tableButton.Classes.Set("current", !scale);
        timelineButton.Classes.Set("current", scale);
        AutomationProperties.SetHelpText(tableButton, scale ? "Показать таблицу" : "Выбрано");
        AutomationProperties.SetHelpText(timelineButton, scale ? "Выбрано" : "Показать шкалу");
        list.ItemTemplate = new FuncDataTemplate<MethodSeries>((row, _) => row == null ? null : BuildRow(row));
        SetHeader();
        ShowDetails();
    }

    internal void Display(IReadOnlyList<MethodSeries> rows)
    {
        if (ReferenceEquals(rows, snapshot)) return;
        snapshot = rows;
        axis = MethodAxis.From(rows);
        peak = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        total = rows.Sum(r => r.Count);
        OrderRows(rows);
    }

    private void OrderRows(IReadOnlyList<MethodSeries> rows)
    {
        IOrderedEnumerable<MethodSeries> Ordered<TKey>(Func<MethodSeries, TKey> key) =>
            ascending ? rows.OrderBy(key) : rows.OrderByDescending(key);

        var ordered = sort switch
        {
            SortBy.Address => Ordered(r => r.Name),
            SortBy.Interval => Ordered(r => r.AverageInterval ?? (ascending ? double.PositiveInfinity : double.NegativeInfinity)),
            SortBy.Duration => Ordered(r => r.AverageDuration < 0 && ascending ? double.PositiveInfinity : r.AverageDuration),
            SortBy.Errors => Ordered(r => r.Errors),
            _ => Ordered(r => r.Count)
        };
        Rows = ordered.ThenBy(r => r.Key, StringComparer.Ordinal).ToArray();
        var target = Rows.FirstOrDefault(r => r.Key == selectedKey) ?? Rows.FirstOrDefault();
        bool focused = list.IsKeyboardFocusWithin;
        updating = true;
        try
        {
            list.ItemsSource = Rows;
            list.SelectedItem = target;
        }
        finally { updating = false; }
        SetHeader();
        SelectCurrent();
        if (focused && !list.IsKeyboardFocusWithin) FocusList();
    }

    private void SelectCurrent()
    {
        if (Selected is { } row) selectedKey = row.Key;
        ShowDetails();
        SelectionChanged?.Invoke();
    }

    private ColumnDefinitions Columns() => timeline ? new("2.7*,90,120,4*") : new("2.5*,1.3*,1.2*,1.5*,.9*");

    private void SetHeader()
    {
        static string Word(int n, string root) => root + ((n % 100) is >= 11 and <= 14 ? "ов" :
            (n % 10) switch { 1 => "", 2 or 3 or 4 => "а", _ => "ов" });
        caption.Text = $"{Rows.Count:N0} {Word(Rows.Count, "метод")} · {total:N0} {Word(total, "вызов")}";
        if (timeline && sort is SortBy.Errors or SortBy.Duration)
            caption.Text += " · " + (sort == SortBy.Errors ? "Ошибки" : "Ср. длительность") + (ascending ? " ↑" : " ↓");
        ToolTip.SetTip(caption, caption.Text);
        empty.IsVisible = Rows.Count == 0;
        int focus = header.Children.ToList().FindIndex(c => c.IsKeyboardFocusWithin);
        header.Children.Clear();
        header.ColumnDefinitions = Columns();
        Column(0, SortBy.Address, "Метод API", "HTTP-метод и адрес без параметров запроса");
        Column(1, SortBy.Calls, "Вызовы", "Число вызовов в выборке");
        Column(2, SortBy.Interval, "Ср. интервал", "Среднее время между началами соседних вызовов одного метода");
        if (timeline)
        {
            if (Rows.Count != 0) Add(header, new MethodTimeline(axis), 0, 3);
        }
        else
        {
            Column(3, SortBy.Duration, "Ср. длительность", "Средняя длительность одного запроса");
            Column(4, SortBy.Errors, "Ошибки", "Число ответов 4xx и 5xx");
        }
        if (focus >= 0 && focus < header.Children.Count) header.Children[focus].Focus();

        void Column(int i, SortBy key, string title, string tip)
        {
            var button = Button(title, () =>
            {
                ascending = key == sort ? !ascending : key is SortBy.Interval or SortBy.Address;
                sort = key;
                OrderRows(Rows);
                header.Children[i].Focus(NavigationMethod.Directional);
                if (Selected != null) list.ScrollIntoView(Selected);
            });
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.VerticalAlignment = VerticalAlignment.Stretch;
            button.HorizontalContentAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            button.FontWeight = FontWeight.SemiBold;
            button.BorderThickness = new(0);
            button.Padding = new Thickness(i == 0 ? 12 : 2, 2, 12, 2);
            button.Bind(TemplatedControl.FontSizeProperty, new DynamicResourceExtension("SecondaryFontSize"));
            if (sort == key)
            {
                var arrow = new IconGlyph { Kind = ascending ? "ArrowUp" : "ArrowDown", Width = 13, Height = 13 };
                arrow.Bind(IconGlyph.ForegroundProperty, new DynamicResourceExtension("Accent"));
                button.Content = Row(arrow, Label(title));
                AutomationProperties.SetHelpText(button, ascending ? "По возрастанию" : "По убыванию");
            }
            AutomationProperties.SetName(button, title);
            ToolTip.SetTip(button, tip);
            Add(header, button, 0, i);
        }
    }

    private Control BuildRow(MethodSeries row)
    {
        var grid = new Grid { ColumnDefinitions = Columns(), MinHeight = 40 };
        Add(grid, Address(row, false), 0);
        var count = Number($"{row.Count:N0}");
        if (timeline)
        {
            Add(grid, count, 0, 1);
            Add(grid, new MethodTimeline(axis, row), 0, 3);
        }
        else
        {
            var meter = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
            var track = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
            track.ColumnDefinitions.Add(new(new GridLength(row.Count, GridUnitType.Star)));
            track.ColumnDefinitions.Add(new(new GridLength(Math.Max(0, peak - row.Count), GridUnitType.Star)));
            track.Bind(BackgroundProperty, new DynamicResourceExtension("Line"));
            var bar = new Border { CornerRadius = new(2), MinWidth = 2 };
            bar.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Accent"));
            Add(track, bar, 0);
            count.MinWidth = 25;
            Add(meter, track, 0);
            Add(meter, count, 0, 1);
            Add(grid, meter, 0, 1);
            Add(grid, Number(Time(row.AverageDuration)), 0, 3);
            Add(grid, Number($"{row.Errors:N0}", row.Errors > 0 ? "Error" : "Muted"), 0, 4);
        }
        var interval = Number(Time(row.AverageInterval));
        if (row.Count == 1) ToolTip.SetTip(interval, "Один вызов в выборке");
        Add(grid, interval, 0, 2);
        var item = new Border { Classes = { "methodRow" }, BorderThickness = new(3, 0, 0, 0), Child = grid };
        var line = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = item };
        line.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Line"));
        AutomationProperties.SetName(line, $"{row.Verb} {row.Address} · Вызовов {row.Count} · Ср. интервал {Time(row.AverageInterval)} · Ошибок {row.Errors}");
        return line;
    }

    private static TextBlock Number(string text, string color = "Ink")
    {
        var value = Label(text);
        value.Margin = new(0, 0, 12, 0);
        value.TextAlignment = TextAlignment.Right;
        value.TextTrimming = TextTrimming.CharacterEllipsis;
        value.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(color));
        ToolTip.SetTip(value, text);
        return value;
    }

    private Control Address(MethodSeries row, bool detail) =>
        MethodLabel(row.Verb, row.Address, detail ? row.Address : row.Name, detail, detail && !compact);

    internal static Control MethodLabel(string method, string address, string name, bool detail = false, bool wrap = false)
    {
        var route = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 7, Margin = detail ? default : new(9, 0, 6, 0) };
        var verb = Label(method);
        verb.FontWeight = FontWeight.SemiBold;
        verb.MaxWidth = 94;
        verb.TextTrimming = TextTrimming.CharacterEllipsis;
        verb.HorizontalAlignment = HorizontalAlignment.Center;
        verb.Bind(TextBlock.FontSizeProperty, new DynamicResourceExtension("SecondaryFontSize"));
        bool read = method is "GET" or "HEAD";
        verb.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(read ? "SocketOutgoing" : "TreeScalar"));
        var badge = new Border { MinWidth = 43, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new(4), Padding = new(4, 2), Child = verb };
        badge.Bind(Border.BackgroundProperty, new DynamicResourceExtension(read ? "HighlightGreen" : "HighlightAmber"));
        var path = Label(name);
        path.FontWeight = FontWeight.SemiBold;
        if (wrap) path.TextWrapping = TextWrapping.Wrap;
        else path.TextTrimming = TextTrimming.LeadingCharacterEllipsis;
        Add(route, badge, 0);
        if (address.Length > name.Length)
        {
            var context = MethodContext(address[..^name.Length]);
            var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { path, context } };
            Add(route, lines, 0, 1);
        }
        else Add(route, path, 0, 1);
        ToolTip.SetTip(route, $"{method} {address}");
        return route;
    }

    private static Control MethodContext(string prefix)
    {
        // Leave the common HTTPS scheme to the full address in the details and tooltip.
        if (prefix.StartsWith("https://", StringComparison.Ordinal)) prefix = prefix["https://".Length..];
        int scheme = prefix.IndexOf("://", StringComparison.Ordinal);
        int split = prefix.IndexOf('/', scheme < 0 ? 0 : scheme + 3);
        var host = Small(split < 0 ? prefix : prefix[..split]);
        host.TextWrapping = TextWrapping.NoWrap;
        host.TextTrimming = TextTrimming.CharacterEllipsis;
        if (split < 0) return host;

        // Keep different origins distinguishable even if the directory has to shrink.
        var directory = Small(prefix[split..]);
        directory.TextWrapping = TextWrapping.NoWrap;
        directory.TextTrimming = TextTrimming.PathSegmentEllipsis;
        DockPanel.SetDock(host, Dock.Left);
        return new DockPanel { Children = { host, directory } };
    }

    private void ShowDetails()
    {
        details.IsVisible = Selected != null;
        if (Selected is not { } row)
        {
            detailScroll.Content = null;
            return;
        }
        if (compact)
        {
            var summary = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 };
            string range = row.Count == 1 ? "Один вызов" : $"Интервал {Time(row.MinInterval)} – {Time(row.MaxInterval)}";
            if (!timeline && row.Count != 1) range += $"   Медиана {Time(row.MedianInterval)}";
            Add(summary, Address(row, true), 0);
            Add(summary, Small($"{range}     Ср. длительность {Time(row.AverageDuration)}    P95 {Time(row.P95)}     4xx / 5xx   {row.ClientErrors} / {row.ServerErrors}"), 0, 1);
            detailScroll.Content = summary;
            return;
        }
        var body = new Grid { RowDefinitions = new("Auto,Auto"), RowSpacing = 8 };
        var top = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        Add(top, Address(row, true), 0);
        string first = row.Calls[0].Started.ToLocalTime().ToString("HH:mm:ss");
        string last = row.Calls[^1].Started.ToLocalTime().ToString("HH:mm:ss");
        Add(top, timeline ? Legend() : Small(row.Count == 1 ? $"Вызов  {first}" : $"Первый  {first}     Последний  {last}"), 0, 1);
        Add(body, top, 0);
        var values = new Grid { ColumnDefinitions = timeline ? new("1.3*,*,*,*") : new("1.6*,1.2*,.8*"), ColumnSpacing = 12 };
        string interval = row.Count == 1 ? "Один вызов в выборке" : timeline ?
            $"{Time(row.MinInterval)} – {Time(row.MaxInterval)}" :
            $"Мин. {Time(row.MinInterval)}    Медиана {Time(row.MedianInterval)}    Макс. {Time(row.MaxInterval)}";
        Metric(0, timeline ? "Интервал, мин. – макс." : "Интервал между вызовами", interval);
        Metric(1, timeline ? "Ср. длительность" : "Длительность запроса", timeline ? Time(row.AverageDuration) :
            $"Средняя {Time(row.AverageDuration)}    P95 {Time(row.P95)}");
        if (timeline) Metric(2, "Длительность P95", Time(row.P95));
        Metric(timeline ? 3 : 2, "Ошибки 4xx / 5xx", $"{row.ClientErrors:N0} / {row.ServerErrors:N0}", row.Errors > 0);
        Add(body, values, 1);
        detailScroll.Content = body;

        void Metric(int i, string title, string value, bool error = false)
        {
            var text = Label(value);
            text.FontWeight = FontWeight.SemiBold;
            text.TextWrapping = TextWrapping.Wrap;
            if (error) text.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Error"));
            var group = new StackPanel { Spacing = 2, Children = { Small(title), text } };
            if (title.Contains("P95") || value.Contains("P95"))
                ToolTip.SetTip(group, "Не менее 95 % запросов завершились за время P95 или быстрее");
            Add(values, group, 0, i);
        }
    }

    private static TextBlock Small(string text)
    {
        var label = Note(text);
        label.Bind(TextBlock.FontSizeProperty, new DynamicResourceExtension("SecondaryFontSize"));
        return label;
    }

    private static Control Legend()
    {
        static Border Mark(double w, double h, string color)
        {
            var shape = new Border { Width = w, Height = h };
            shape.Bind(Border.BackgroundProperty, new DynamicResourceExtension(color));
            return shape;
        }
        var series = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
        for (int i = 0; i < 3; i++) series.Children.Add(Mark(3, 3, "Accent"));
        var failure = Mark(8, 8, "Error");
        failure.RenderTransform = new RotateTransform(45);
        failure.Margin = new(10, 0, 2, 0);
        return Row(Mark(3, 13, "Accent"), Small("Начало вызова"), series, Small("Серия"), failure, Small("Ошибка 4xx или 5xx"));
    }
}
