using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class PauseQueueWindow : Window
{
    private readonly ObservableCollection<PendingPause> rows = [];
    private readonly Dictionary<Guid, BreakpointPauseEditor> drafts = [];
    private readonly ApiEditorHintContext hints;
    private readonly ListBox list = new() { Name = "PauseList", Classes = { "pauseList" } };
    private readonly TextBlock count = Label("");
    private readonly Border editor = new();
    private readonly TextBlock empty = Note("Нет приостановленных обменов");
    private readonly Button cancel;
    private readonly Button resume;
    private readonly Button resumeAll;
    private bool refreshing;

    internal PauseQueueWindow(ApiEditorHintContext hints, Action openRules)
    {
        this.hints = hints;
        Title = "Очередь пауз";
        Width = 1080;
        Height = 660;
        MinWidth = 750;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        count.FontWeight = FontWeight.SemiBold;
        AutomationProperties.SetName(list, "Приостановленные обмены");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.ItemsSource = rows;
        list.ItemTemplate = new FuncDataTemplate<PendingPause>((pause, _) => pause == null ? null : RowContent(pause));
        list.SelectionChanged += (_, _) => { if (!refreshing) ShowSelection(); };
        var rules = Button("Правила брейкпоинтов", () =>
        {
            WindowState = WindowState.Minimized;
            openRules();
        });
        var sidebar = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 9 };
        Add(sidebar, count, 0);
        Add(sidebar, list, 1);
        Add(sidebar, rules, 2);

        empty.HorizontalAlignment = HorizontalAlignment.Center;
        var columns = new Grid { ColumnDefinitions = new("3*,5,7*") };
        columns.ColumnDefinitions[0].MinWidth = 185;
        columns.ColumnDefinitions[2].MinWidth = 330;
        Add(columns, Panel(sidebar), 0);
        Add(columns, new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch
        }, 0, 1);
        Add(columns, Panel(editor, "Surface"), 0, 2);

        cancel = Button("Отменить обмен", () => (list.SelectedItem as PendingPause)?.Cancel());
        resume = Button("Продолжить", () =>
        {
            if (list.SelectedItem is PendingPause pause) Continue([pause]);
        }, primary: true);
        resumeAll = Button("Продолжить все", () => Continue(rows));
        var actions = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 6,
            Children = { cancel, resume, resumeAll }
        };
        var root = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 12, Margin = new Thickness(12) };
        Add(root, columns, 0);
        Add(root, actions, 1);
        Content = root;
    }

    private static Control RowContent(PendingPause pause)
    {
        var stage = pause.Stage == "Response" ? "Ответ" : "Запрос";
        var heading = Label($"{stage} · {pause.RequestMethod}");
        heading.FontWeight = FontWeight.SemiBold;
        var url = Label(pause.RequestUrl);
        url.TextWrapping = TextWrapping.Wrap;
        url.MaxLines = 2;
        var rule = Note(pause.RuleName);
        rule.TextWrapping = TextWrapping.NoWrap;
        heading.TextTrimming = url.TextTrimming = rule.TextTrimming = TextTrimming.CharacterEllipsis;
        var row = new StackPanel { Spacing = 3, Margin = new Thickness(0, 3), Children = { heading, url, rule } };
        ToolTip.SetTip(row, pause.RequestUrl);
        AutomationProperties.SetName(row, $"{stage} {pause.RequestMethod} {pause.RequestUrl} · {pause.RuleName}");
        return row;
    }

    internal void Refresh(IReadOnlyList<PendingPause> pending)
    {
        // The engine snapshot has no ordering guarantee. Keep existing rows and append arrivals.
        var ids = pending.Where(p => !p.Completion.IsCompleted).Select(p => p.Id).ToHashSet();
        int index = Math.Max(0, list.SelectedIndex);
        refreshing = true;
        try
        {
            for (int i = rows.Count - 1; i >= 0; --i)
            {
                if (ids.Remove(rows[i].Id)) continue;
                drafts.Remove(rows[i].Id);
                rows.RemoveAt(i);
            }
            foreach (var pause in pending)
                if (ids.Contains(pause.Id)) rows.Add(pause);
            if (list.SelectedItem == null && rows.Count > 0) list.SelectedIndex = Math.Min(index, rows.Count - 1);
        }
        finally { refreshing = false; }
        count.Text = $"На паузе · {rows.Count}";
        resumeAll.IsEnabled = rows.Count > 0;
        ShowSelection();
    }

    private void ShowSelection()
    {
        var selected = list.SelectedItem as PendingPause;
        cancel.IsEnabled = resume.IsEnabled = selected != null;
        if (selected == null)
        {
            editor.Child = empty;
            return;
        }
        // Only visited exchanges need an editor. Keep incomplete fields, tabs and undo history intact.
        if (!drafts.TryGetValue(selected.Id, out var draft))
            drafts.Add(selected.Id, draft = new BreakpointPauseEditor(selected, hints));
        if (editor.Child != draft) editor.Child = draft;
    }

    private void Continue(IEnumerable<PendingPause> selected)
    {
        var ready = new List<(PendingPause Pause, Packet? Changes)>();
        foreach (var pause in selected)
        {
            if (pause.Completion.IsCompleted) continue;
            Packet? changes = null;
            if (drafts.TryGetValue(pause.Id, out var draft) && !draft.TryPrepare(out changes))
            {
                list.SelectedItem = pause;
                list.ScrollIntoView(pause);
                return;
            }
            ready.Add((pause, changes));
        }
        foreach (var (pause, changes) in ready) pause.Continue(changes);
    }
}
