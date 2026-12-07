using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class JournalCleanupWindow : Window
{
    private readonly TraceSession session;
    private readonly Exchange? anchor;
    private readonly Func<Exchange, bool>? matches;
    private readonly StackPanel form = new() { Spacing = 9 };
    private readonly RadioButton all = Option("Все записи", "CleanupMode");
    private readonly RadioButton before = Option("Записи старше даты и времени", "CleanupMode");
    private readonly RadioButton beforeAnchor = Option("Записи старше выделенной", "CleanupMode");
    private readonly RadioButton current = Option("По текущим фильтрам", "CleanupScope");
    private readonly RadioButton whole = Option("Весь журнал", "CleanupScope");
    private readonly CalendarDatePicker date = new()
    {
        Watermark = "Выберите дату", SelectedDateFormat = CalendarDatePickerFormat.Custom,
        CustomDateFormatString = "dd.MM.yyyy", FirstDayOfWeek = DayOfWeek.Monday,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly TimePicker time = new()
    {
        ClockIdentifier = "24HourClock", UseSeconds = true,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly StackPanel dateFields;
    private readonly TextBlock anchorInfo, summary = Note(), pinned = Note(), error = Note(), scopeInfo;
    private readonly Button cancel = Button("Отмена", null), delete = Button("Удалить", null, primary: true);
    private CancellationTokenSource? loading;
    private JournalCleanupPreview? preview;
    private bool deleting, closed;

    private static RadioButton Option(string label, string group) =>
        new() { Content = label, GroupName = group, Classes = { "compactCheck" } };

    internal JournalCleanupWindow(TraceSession session, Exchange? anchor, Func<Exchange, bool>? matches, string scope, string restrictions)
    {
        this.session = session;
        this.anchor = anchor;
        this.matches = matches;
        Title = "Выборочная очистка";
        Width = 400;
        MaxHeight = 600;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        date.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<TextBox>("PART_TextBox") is { } input) input.IsReadOnly = true;
        };
        var now = DateTime.Now;
        date.SelectedDate = now.Date;
        time.SelectedTime = new TimeSpan(now.Hour, now.Minute, now.Second);
        dateFields = new StackPanel { Spacing = 5, Children = { Field("Дата", date), Field("Время", time) } };
        anchorInfo = Note(anchor == null ? "" : $"№{anchor.Id} · {anchor.Request.Method} {anchor.Path}\n{anchor.Started.ToLocalTime():dd.MM.yyyy HH:mm:ss.fff}");
        scopeInfo = Note(restrictions);
        scopeInfo.MaxLines = 3;
        scopeInfo.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(scopeInfo, restrictions);
        current.Content = scope;
        current.IsVisible = matches != null;
        current.IsChecked = matches != null;
        whole.IsChecked = matches == null;
        beforeAnchor.IsEnabled = anchor != null;
        (anchor == null ? before : beforeAnchor).IsChecked = true;
        form.Children.Add(new StackPanel { Spacing = 3, Children =
        {
            Label("Что удалить"), all, before, beforeAnchor,
            new TextBlock { Text = "Выделите одну запись в журнале.", Classes = { "muted" }, IsVisible = anchor == null },
            dateFields, anchorInfo
        } });
        form.Children.Add(new StackPanel { Spacing = 3, Children = { Label("Область"), current, scopeInfo, whole } });
        form.Children.Add(Panel(new StackPanel { Spacing = 3, Children = { summary, pinned } }));
        delete.IsEnabled = false;
        cancel.IsCancel = true;
        var buttons = Row(cancel, delete);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var root = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(new ScrollViewer { Margin = new Thickness(0, 0, 0, 10), Content =
            new StackPanel { Spacing = 6, Children = { form, error } } });
        Content = root;

        foreach (var option in new[] { all, before, beforeAnchor, current, whole })
            option.IsCheckedChanged += async (_, _) => await Refresh();
        date.SelectedDateChanged += async (_, _) => await Refresh();
        time.SelectedTimeChanged += async (_, _) => await Refresh();
        Opened += async (_, _) => { cancel.Focus(); await Refresh(); };
        cancel.Click += (_, _) => Close();
        delete.Click += async (_, _) => await Delete();
        Closing += (_, e) => e.Cancel = deleting;
        Closed += (_, _) => { closed = true; loading?.Cancel(); };
    }

    private async Task Refresh(string message = "")
    {
        loading?.Cancel();
        preview = null;
        delete.IsEnabled = false;
        dateFields.IsVisible = before.IsChecked == true;
        anchorInfo.IsVisible = beforeAnchor.IsChecked == true;
        scopeInfo.IsVisible = current.IsChecked == true;
        pinned.IsVisible = false;
        Message(error, message, "Error");
        DateTimeOffset? cutoff = anchorInfo.IsVisible ? anchor?.Started : null;
        if (dateFields.IsVisible)
        {
            if (date.SelectedDate is not { } day || time.SelectedTime is not { } clock)
            {
                summary.Text = "Выберите дату и время.";
                return;
            }
            if (!JournalCleanupPreview.TryCreateLocalCutoff(day.Date + clock, out var selected))
            {
                summary.Text = "Укажите однозначные локальные дату и время.";
                return;
            }
            cutoff = selected;
        }
        using var operation = new CancellationTokenSource();
        loading = operation;
        summary.Text = "Подсчёт записей…";
        try
        {
            var result = await JournalCleanupPreview.PrepareAsync(session, cutoff,
                current.IsChecked == true ? matches : null, operation.Token);
            if (operation.IsCancellationRequested || closed) return;
            preview = result;
            summary.Text = $"Будет удалено: {result.Ids.Length:N0}";
            pinned.IsVisible = result.PinnedCount != 0;
            pinned.Text = $"В том числе закреплённых: {result.PinnedCount:N0}";
            delete.IsEnabled = result.Ids.Length > 0;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (operation.IsCancellationRequested || closed) return;
            summary.Text = "Не удалось подсчитать записи.";
            Message(error, ex.Message, "Error");
        }
        finally { if (ReferenceEquals(loading, operation)) loading = null; }
    }

    private async Task Delete()
    {
        if (deleting || preview is not { Ids.Length: > 0 } selected) return;
        deleting = true;
        form.IsEnabled = cancel.IsEnabled = delete.IsEnabled = false;
        summary.Text = "Удаление записей…";
        try
        {
            int count = await Task.Run(() => session.RemoveJournalEntries(selected.Ids));
            deleting = false;
            Close(count);
        }
        catch (Exception ex)
        {
            deleting = false;
            form.IsEnabled = cancel.IsEnabled = true;
            await Refresh(ex.Message);
        }
    }
}
