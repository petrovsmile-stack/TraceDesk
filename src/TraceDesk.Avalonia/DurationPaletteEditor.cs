using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class DurationPaletteEditor : StackPanel
{
    private static readonly (string Name, string Hex)[] Swatches =
    [
        ("Бирюзовый", "#52B8AF"), ("Мятный", "#6BC38D"), ("Оливковый", "#A5BA6A"),
        ("Янтарный", "#E4AF58"), ("Медный", "#DE875B"), ("Коралловый", "#D66972"),
        ("Голубой", "#6FB6FF"), ("Синий", "#5488D4"), ("Лиловый", "#A68BD4"),
        ("Розовый", "#D18CB1"), ("Сланцевый", "#9099A4"), ("Графитовый", "#5C6472")
    ];

    private readonly StackPanel intervals = new() { Spacing = 4 };
    private readonly TextBox overflow = Input("", "Цвет остальных значений");
    private readonly TextBox timeout = Input("", "Цвет таймаута");
    private readonly ContentControl sample = new() { Classes = { "durationBadge" } };
    private readonly TextBlock status = Label("");
    private readonly Border statusBadge = new() { Classes = { "journalBadge" } };
    private readonly TextBlock error = Note();
    private readonly List<(TextBox Limit, TextBox Hex)> fields = [];
    private readonly JournalFormat format = new();

    internal string Draft() => System.Text.Json.JsonSerializer.Serialize(new
    {
        Intervals = fields.Select(field => new { Limit = field.Limit.Text?.Trim(), Color = field.Hex.Text?.Trim().ToUpperInvariant() }),
        Overflow = overflow.Text?.Trim().ToUpperInvariant(),
        Timeout = timeout.Text?.Trim().ToUpperInvariant()
    });

    public DurationPaletteEditor(JournalDurationPalette.Settings settings)
    {
        Width = 400;
        Spacing = 6;
        var heading = Columns(Note("Менее, мс"), Note("Цвет"));
        Children.Add(heading);
        Children.Add(new ScrollViewer { MaxHeight = 235, Content = intervals });
        Children.Add(Button("+ Интервал", () =>
        {
            long last = LastLimit();
            var limit = AddInterval(last <= long.MaxValue - 100 ? (last + 100).ToString() : "", overflow.Text ?? "");
            limit.Focus();
            limit.SelectAll();
            limit.BringIntoView();
        }));
        Children.Add(Columns(Label("Остальные значения"), ColorField(overflow, () => Preview(overflow, LastLimit()))));
        Children.Add(Columns(Label("Таймаут 408 / 504"), ColorField(timeout, () => Preview(timeout, 1000, 504))));

        var method = new Border { Classes = { "journalBadge" }, Background = BrushFor("GET", "MethodBackground"),
            Child = new TextBlock { Text = "GET", FontWeight = FontWeight.SemiBold, Foreground = BrushFor("GET", "MethodBrush") } };
        statusBadge.Child = status;
        Children.Add(ToolEditorUi.Panel(Row(Note("В журнале"), method, statusBadge, sample), "Surface"));
        Children.Add(Button("По умолчанию", () => Populate(JournalDurationPalette.Defaults)));
        Children.Add(error);
        Populate(settings);
    }

    private static Grid Columns(Control left, Control right, Control? action = null)
    {
        var grid = new Grid { ColumnDefinitions = new("*,154,30"), ColumnSpacing = 6 };
        Add(grid, left, 0);
        Add(grid, right, 0, 1);
        if (action != null) Add(grid, action, 0, 2);
        return grid;
    }

    private void Populate(JournalDurationPalette.Settings settings)
    {
        intervals.Children.Clear();
        fields.Clear();
        foreach (var interval in settings.Intervals) AddInterval(interval.BelowMs.ToString(), interval.Color);
        overflow.Text = settings.Overflow;
        timeout.Text = settings.Timeout;
        error.IsVisible = false;
        PreviewFirst();
    }

    private void PreviewFirst()
    {
        if (fields.Count == 0) Preview(overflow, 0);
        else Preview(fields[0].Hex, Below(fields[0].Limit));
    }

    private long LastLimit() => fields.Count > 0 && long.TryParse(fields[^1].Limit.Text, out long n) ? Math.Max(0, n) : 0;
    private static long Below(TextBox limit) => long.TryParse(limit.Text, out long n) && n > 0 ? n - 1 : 0;

    private TextBox AddInterval(string threshold, string color)
    {
        var limit = Input(threshold, "Верхняя граница, мс");
        var hex = Input(color, "Цвет интервала");
        void Show() => Preview(hex, Below(limit));
        var row = Columns(limit, ColorField(hex, Show));
        Add(row, IconButton("Close", "Удалить интервал", () =>
        {
            intervals.Children.Remove(row);
            fields.Remove((limit, hex));
            PreviewFirst();
        }), 0, 2);
        limit.GotFocus += (_, _) => Show();
        limit.TextChanged += (_, _) => { if (limit.IsFocused) Show(); };
        fields.Add((limit, hex));
        intervals.Children.Add(row);
        return limit;
    }

    private static Grid ColorField(TextBox hex, Action preview)
    {
        var chip = new Border { Width = 18, Height = 14, CornerRadius = new(4) };
        var picker = new Button { Content = chip, Classes = { "tool" }, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(picker, "Выбрать цвет из палитры");
        ToolTip.SetTip(picker, "Выбрать цвет из палитры");
        void Paint() => chip.Background = TryColor(hex.Text, out var color) ? new SolidColorBrush(color) : Brushes.Transparent;
        Paint();
        hex.GotFocus += (_, _) => preview();
        hex.TextChanged += (_, _) => { Paint(); if (hex.IsFocused) preview(); };
        var flyout = new Flyout();
        picker.Flyout = flyout;
        flyout.Opening += (_, _) =>
        {
            preview();
            var colors = new UniformGrid { Columns = 6 };
            flyout.Content = colors;
            foreach (var (name, value) in Swatches)
            {
                var button = new Button { Width = 34, Height = 32, Padding = new(4), Classes = { "tool" },
                    Content = new Border { Width = 20, Height = 18, Background = Brush.Parse(value), CornerRadius = new(4),
                        Child = string.Equals(value, hex.Text, StringComparison.OrdinalIgnoreCase)
                            ? new TextBlock { Text = "✓", Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center } : null } };
                AutomationProperties.SetName(button, name);
                ToolTip.SetTip(button, name + " · " + value);
                button.Click += (_, _) => { hex.Text = value; Paint(); preview(); flyout.Hide(); };
                colors.Children.Add(button);
            }
        };
        var grid = new Grid { ColumnDefinitions = new("36,*"), ColumnSpacing = 4 };
        Add(grid, picker, 0);
        Add(grid, hex, 0, 1);
        return grid;
    }

    private static bool TryColor(string? text, out Color color)
    {
        color = default;
        return text?.Trim() is { Length: 7 } value && value[0] == '#' && Color.TryParse(value, out color);
    }

    private IBrush? BrushFor(object value, string key) =>
        format.Convert(value, typeof(IBrush), key, CultureInfo.CurrentCulture) as IBrush;

    private void Preview(TextBox hex, long milliseconds, int code = 200)
    {
        sample.Background = TryColor(hex.Text, out var color) ? new SolidColorBrush(color) : Brushes.Transparent;
        sample.Content = JournalFormat.FormatDuration(milliseconds);
        status.Text = code.ToString();
        status.Foreground = BrushFor(code, "StatusBrush");
        statusBadge.Background = BrushFor(code, "StatusBackground");
    }

    internal JournalDurationPalette.Settings? Read()
    {
        long previous = 0;
        var result = new List<JournalDurationPalette.Interval>();
        foreach (var (limit, hex) in fields)
        {
            if (!long.TryParse(limit.Text, out long value) || value <= previous)
                return Invalid(limit, $"Введите границу больше {previous} мс.");
            if (!TryColor(hex.Text, out _)) return Invalid(hex, "Выберите цвет или введите #RRGGBB.");
            previous = value;
            result.Add(new(value, hex.Text!.Trim()));
        }
        foreach (var hex in new[] { overflow, timeout })
            if (!TryColor(hex.Text, out _)) return Invalid(hex, "Выберите цвет или введите #RRGGBB.");
        return new(result.ToArray(), overflow.Text!.Trim(), timeout.Text!.Trim());
    }

    private JournalDurationPalette.Settings? Invalid(TextBox field, string reason)
    {
        error.IsVisible = true;
        Message(error, reason, "Error");
        field.Focus();
        field.SelectAll();
        field.BringIntoView();
        return null;
    }
}
