using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

internal static class JournalCleanupDialog
{
    internal static int? Show(Window owner, TraceSession session, Exchange? anchor, Func<Exchange, bool>? matches, string restrictions)
    {
        var layout = Ui.Shell(owner, "Выборочная очистка", out var dialog, 410, 475);
        dialog.ResizeMode = ResizeMode.NoResize;
        dialog.SizeToContent = SizeToContent.Height;
        dialog.MinHeight = 0;
        dialog.MaxHeight = Math.Min(600, SystemParameters.WorkArea.Height);
        if (owner.ActualWidth > 670 && PresentationSource.FromVisual(owner)?.CompositionTarget is { } display)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            var position = display.TransformFromDevice.Transform(owner.PointToScreen(new(owner.ActualWidth - dialog.Width - 20, 72)));
            dialog.Left = position.X;
            dialog.Top = position.Y;
        }

        RadioButton Option(string label, string group) => new() { Content = label, GroupName = group, Margin = new(0, 3, 0, 3) };
        var all = Option("Все записи", "CleanupMode");
        var before = Option("Записи старше даты и времени", "CleanupMode");
        var beforeAnchor = Option("Записи старше выделенной", "CleanupMode");
        var current = Option("По текущим фильтрам", "CleanupScope");
        var whole = Option("Весь журнал", "CleanupScope");
        beforeAnchor.IsEnabled = anchor != null;
        (anchor == null ? before : beforeAnchor).IsChecked = true;
        current.Visibility = matches == null ? Visibility.Collapsed : Visibility.Visible;
        current.IsChecked = matches != null;
        whole.IsChecked = matches == null;

        var date = Ui.Text();
        var time = Ui.Text();
        AutomationProperties.SetName(date, "Дата");
        AutomationProperties.SetName(time, "Время");
        var dateFields = new StackPanel();
        Ui.Field(dateFields, "Дата (ДД.ММ.ГГГГ)", date);
        Ui.Field(dateFields, "Время (ЧЧ:ММ:СС)", time);
        var anchorInfo = Ui.HelpText(anchor == null ? "" :
            $"№{anchor.Id} · {anchor.Request.Method} {anchor.Path}\n{anchor.Started.ToLocalTime():dd.MM.yyyy HH:mm:ss.fff}");
        var scopeInfo = Ui.HelpText(restrictions);
        scopeInfo.MaxHeight = 48;
        scopeInfo.TextTrimming = TextTrimming.CharacterEllipsis;
        scopeInfo.ToolTip = restrictions;
        var form = new StackPanel();
        Ui.Field(form, "Что удалить", all);
        form.Children.Add(before);
        form.Children.Add(beforeAnchor);
        if (anchor == null) form.Children.Add(Ui.HelpText("Выделите одну запись в журнале."));
        form.Children.Add(dateFields);
        form.Children.Add(anchorInfo);
        Ui.Field(form, "Область", current);
        form.Children.Add(scopeInfo);
        form.Children.Add(whole);
        var summary = Ui.HelpText("");
        var pinned = Ui.HelpText("");
        var error = Ui.HelpText("");

        bool deleting = false, closed = false;
        int? removed = null;
        CancellationTokenSource? loading = null;
        JournalCleanupPreview? preview = null;
        var cancel = Ui.Button("Отмена", () => dialog.Close());
        cancel.IsCancel = true;
        var delete = Ui.Primary(new Button { Content = "Удалить", IsEnabled = false });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, delete } };
        Ui.Dock(layout, buttons, Dock.Bottom);
        layout.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content =
            new StackPanel { Children = { form, summary, pinned, error } } });

        async Task Refresh(string message = "")
        {
            loading?.Cancel();
            preview = null;
            delete.IsEnabled = false;
            dateFields.Visibility = before.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            anchorInfo.Visibility = beforeAnchor.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            scopeInfo.Visibility = current.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            pinned.Visibility = Visibility.Collapsed;
            error.Text = message;
            error.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            DateTimeOffset? cutoff = beforeAnchor.IsChecked == true ? anchor?.Started : null;
            if (before.IsChecked == true)
            {
                if (!JournalCleanupPreview.TryParseLocalCutoff(date.Text, time.Text, out var manual))
                {
                    summary.Text = "Укажите однозначные локальные дату и время.";
                    return;
                }
                cutoff = manual;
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
                pinned.Visibility = result.PinnedCount == 0 ? Visibility.Collapsed : Visibility.Visible;
                pinned.Text = $"В том числе закреплённых: {result.PinnedCount:N0}";
                delete.IsEnabled = result.Ids.Length > 0;
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (operation.IsCancellationRequested || closed) return;
                summary.Text = "Не удалось подсчитать записи.";
                error.Text = ex.Message;
                error.Visibility = Visibility.Visible;
            }
            finally { if (ReferenceEquals(loading, operation)) loading = null; }
        }

        foreach (var option in new[] { all, before, beforeAnchor, current, whole })
            option.Checked += async (_, _) => await Refresh();
        date.TextChanged += async (_, _) => await Refresh();
        time.TextChanged += async (_, _) => await Refresh();
        dialog.Loaded += async (_, _) => { cancel.Focus(); await Refresh(); };
        dialog.Closing += (_, e) => e.Cancel = deleting;
        dialog.Closed += (_, _) => { closed = true; loading?.Cancel(); };
        delete.Click += async (_, _) =>
        {
            if (deleting || preview is not { Ids.Length: > 0 } selected) return;
            deleting = true;
            form.IsEnabled = cancel.IsEnabled = delete.IsEnabled = false;
            summary.Text = "Удаление записей…";
            try
            {
                removed = await Task.Run(() => session.RemoveJournalEntries(selected.Ids));
                deleting = false;
                dialog.Close();
            }
            catch (Exception ex)
            {
                deleting = false;
                form.IsEnabled = cancel.IsEnabled = true;
                await Refresh(ex.Message);
            }
        };
        dialog.ShowDialog();
        return removed;
    }
}
