using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class ExchangeComparison
{
    private readonly HashSet<int> expandedFolds = [];
    private PaneSearch leftSearch = null!, rightSearch = null!;
    private bool searchRight;
    private bool syncingEditors;
    private Dictionary<ComparedLine, ComparisonSyntax.Token[]> leftSyntax = [], rightSyntax = [];
    private IReadOnlyList<ComparisonFold> contextFolds = [];
    private Dictionary<int, string> leftFoldPaths = [], rightFoldPaths = [];

    public static readonly DependencyProperty LeftSearchHitProperty = DependencyProperty.Register(
        nameof(LeftSearchHit), typeof(object), typeof(ExchangeComparison));
    public static readonly DependencyProperty RightSearchHitProperty = DependencyProperty.Register(
        nameof(RightSearchHit), typeof(object), typeof(ExchangeComparison));
    public object? LeftSearchHit => GetValue(LeftSearchHitProperty);
    public object? RightSearchHit => GetValue(RightSearchHitProperty);

    private sealed class PaneSearch(bool right, DispatcherTimer timer)
    {
        internal bool Right { get; } = right;
        internal DispatcherTimer Timer { get; } = timer;
        internal DockPanel Strip { get; } = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(6, 0, 6, 4) };
        internal TextBox Input { get; } = new();
        internal TextBlock Position { get; } = new()
        {
            Width = 92, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        internal List<DiffSearchHit> Hits { get; } = [];
        internal int Index { get; set; } = -1;
        internal Button Previous { get; set; } = null!;
        internal Button Next { get; set; } = null!;
        internal DependencyProperty Highlight => Right ? RightSearchHitProperty : LeftSearchHitProperty;
    }

    private void InitializeNavigation()
    {
        leftSearch = CreateSearch(LeftPane, LeftSearchButton, false);
        rightSearch = CreateSearch(RightPane, RightSearchButton, true);
        ConnectEditor(LeftEditor, RightEditor);
        ConnectEditor(RightEditor, LeftEditor);
        Overview.Jump += index => RevealLine(index, rows[index].LeftText == null);
        Unloaded += (_, _) => { leftSearch.Timer.Stop(); rightSearch.Timer.Stop(); };
    }

    private void ConnectEditor(DiffText editor, DiffText other)
    {
        editor.GotKeyboardFocus += (_, _) => searchRight = editor.RightSide;
        editor.ToggleFold += ToggleFold;
        editor.TextArea.TextView.ScrollOffsetChanged += (_, _) =>
        {
            double offset = editor.TextArea.TextView.VerticalOffset;
            if (syncingEditors || Math.Abs(offset - other.TextArea.TextView.VerticalOffset) < .5) return;
            syncingEditors = true;
            try { ((IScrollInfo)other.TextArea.TextView).SetVerticalOffset(offset); }
            finally { syncingEditors = false; }
        };
    }

    private PaneSearch CreateSearch(StackPanel pane, Button openButton, bool right)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
        var search = new PaneSearch(right, timer);
        timer.Tick += (_, _) => RefreshSearch(search);
        string side = right ? "справа" : "слева";
        pane.GotKeyboardFocus += (_, _) => searchRight = right;
        AutomationProperties.SetName(search.Input, $"Найти {side}");
        AutomationProperties.SetLiveSetting(search.Position, AutomationLiveSetting.Polite);
        search.Input.SetResourceReference(StyleProperty, "BodySearchInput");
        search.Position.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        search.Input.TextChanged += (_, _) => ScheduleSearch(search);

        Button ActionButton(IconKind icon, string label, Action action)
        {
            var button = new Button { ToolTip = label };
            AutomationProperties.SetName(button, label);
            button.SetResourceReference(StyleProperty, "BodySearchButton");
            IconGlyph.SetKind(button, icon);
            DockPanel.SetDock(button, Dock.Right);
            button.Click += (_, _) => action();
            search.Strip.Children.Add(button);
            return button;
        }

        ActionButton(IconKind.Close, $"Закрыть поиск {side}", () => CloseSearch(search, openButton));
        search.Next = ActionButton(IconKind.ArrowDown, $"Следующее совпадение {side}", () => MoveSearch(search, 1));
        search.Previous = ActionButton(IconKind.ArrowUp, $"Предыдущее совпадение {side}", () => MoveSearch(search, -1));
        search.Previous.IsEnabled = search.Next.IsEnabled = false;
        DockPanel.SetDock(search.Position, Dock.Right);
        search.Strip.Children.Add(search.Position);
        search.Strip.Children.Add(search.Input);
        pane.Children.Add(search.Strip);
        return search;
    }

    private void DisplayRows()
    {
        Overview.Update(rows);
        PreviousDifference.IsEnabled = NextDifference.IsEnabled = Overview.HasChanges;
        bool onlyChanges = Mode == ComparisonMode.Differences;
        bool fold = Mode == ComparisonMode.Context;
        var changedKeys = rows.Where(row => row.Changed && row.ElementScope >= 0)
            .Select(row => row.ElementScope).ToHashSet();
        if (!fold && changedKeys.Count == 0)
        {
            ShowRows(onlyChanges ? rows.Where(row => row.Changed).ToArray() : rows);
            return;
        }

        var visible = new List<ComparedLine>();
        int group = -1;
        void Add(ComparedLine row)
        {
            if (group != row.ElementScope)
            {
                group = row.ElementScope;
                if (changedKeys.Contains(group))
                    visible.Add(new(null, null, null, null) { GroupLabel = row.ElementKey, ElementScope = group });
            }
            visible.Add(row);
        }

        for (int i = 0, foldIndex = 0; i < rows.Count;)
        {
            if (onlyChanges && !rows[i].Changed) { i++; continue; }
            if (fold && foldIndex < contextFolds.Count && contextFolds[foldIndex].Start == i)
            {
                var range = contextFolds[foldIndex++];
                bool expanded = expandedFolds.Contains(range.Start);
                visible.Add(new(null, null, null, null)
                {
                    FoldStart = range.Start,
                    FoldCount = range.End - range.Start,
                    FoldExpanded = expanded,
                    LeftFoldPath = leftFoldPaths.GetValueOrDefault(range.End),
                    RightFoldPath = rightFoldPaths.GetValueOrDefault(range.End)
                });
                if (!expanded) { i = range.End; continue; }
            }
            Add(rows[i++]);
        }
        ShowRows(visible);
    }

    private void ShowRows(IReadOnlyList<ComparedLine> visible)
    {
        syncingEditors = true;
        try
        {
            LeftEditor.SetRows(visible, leftSyntax);
            RightEditor.SetRows(visible, rightSyntax);
        }
        finally { syncingEditors = false; }
        RestoreHighlight(LeftEditor, LeftSearchHit);
        RestoreHighlight(RightEditor, RightSearchHit);
    }

    private void RestoreHighlight(DiffText editor, object? highlight)
    {
        if (highlight is KeyValuePair<ComparedLine, DiffSearchHit> entry && VisibleIndex(entry.Key) is >= 0 and var index)
            editor.MarkSearch(index, entry.Value.Start, entry.Value.Length);
    }

    private int VisibleIndex(ComparedLine row)
    {
        var visible = LeftEditor.Rows;
        for (int i = 0; i < visible.Count; i++)
            if (ReferenceEquals(visible[i], row)) return i;
        return -1;
    }

    internal void ToggleFold(ComparedLine marker)
    {
        if (!expandedFolds.Add(marker.FoldStart)) expandedFolds.Remove(marker.FoldStart);
        DisplayRows();
        var updated = LeftEditor.Rows.FirstOrDefault(row => row.IsFold && row.FoldStart == marker.FoldStart);
        if (updated != null) LeftEditor.GoToRow(VisibleIndex(updated));
    }

    private void RevealLine(int index, bool right, int column = 1)
    {
        var row = rows[index];
        if (VisibleIndex(row) < 0)
        {
            var marker = LeftEditor.Rows.FirstOrDefault(line => line.IsFold &&
                index >= line.FoldStart && index < line.FoldStart + line.FoldCount);
            if (marker == null) return;
            expandedFolds.Add(marker.FoldStart);
            DisplayRows();
        }
        (right ? RightEditor : LeftEditor).GoToRow(VisibleIndex(row), column);
    }

    private void MoveDifference(object sender, RoutedEventArgs e) =>
        NavigateDifference(sender == PreviousDifference ? -1 : 1);

    internal bool NavigateDifference(int direction)
    {
        if (!Overview.HasChanges || Side.IsDropDownOpen || Section.IsDropDownOpen) return false;
        Overview.MoveGroup(direction);
        return true;
    }

    private void OpenSearch(object sender, RoutedEventArgs e) =>
        OpenSearch(sender == RightSearchButton ? rightSearch : leftSearch);

    private void OpenSearch(PaneSearch search)
    {
        searchRight = search.Right;
        if (search.Strip.Visibility != Visibility.Visible)
        {
            search.Strip.Visibility = Visibility.Visible;
            ScheduleSearch(search);
        }
        search.Input.Focus();
        search.Input.SelectAll();
    }

    private void CloseSearch(PaneSearch search, Button openButton)
    {
        search.Strip.Visibility = Visibility.Collapsed;
        ScheduleSearch(search);
        openButton.Focus();
    }

    private void ScheduleSearch()
    {
        ScheduleSearch(leftSearch);
        ScheduleSearch(rightSearch);
    }

    private void ScheduleSearch(PaneSearch search)
    {
        search.Timer.Stop();
        search.Hits.Clear();
        search.Index = -1;
        ClearValue(search.Highlight);
        (search.Right ? RightEditor : LeftEditor).ClearSearch();
        search.Position.Text = "";
        search.Previous.IsEnabled = search.Next.IsEnabled = false;
        if (search.Strip.IsVisible && search.Input.Text.Length > 0) search.Timer.Start();
    }

    private void RefreshSearch(PaneSearch search)
    {
        search.Timer.Stop();
        string query = search.Input.Text;
        if (!search.Strip.IsVisible || query.Length == 0) return;
        bool onlyChanges = Mode == ComparisonMode.Differences;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            string? text = search.Right ? row.RightText : row.LeftText;
            if (text == null) continue;
            if (onlyChanges && !row.Changed) continue;
            int start = 0;
            while ((start = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                search.Hits.Add(new(i, search.Right, start, query.Length));
                start += query.Length;
            }
        }
        if (search.Hits.Count == 0) { search.Position.Text = "Нет совпадений"; return; }
        search.Previous.IsEnabled = search.Next.IsEnabled = true;
        MoveSearch(search, 1, navigate: searchRight == search.Right);
    }

    private void MoveSearch(PaneSearch search, int delta, bool navigate = true)
    {
        if (search.Hits.Count == 0) return;
        search.Index = (search.Index + delta + search.Hits.Count) % search.Hits.Count;
        var hit = search.Hits[search.Index];
        var highlight = KeyValuePair.Create(rows[hit.RowIndex], hit);
        SetValue(search.Highlight, highlight);
        RestoreHighlight(search.Right ? RightEditor : LeftEditor, highlight);
        search.Position.Text = $"{search.Index + 1} из {search.Hits.Count}";
        if (!navigate) return;
        searchRight = search.Right;
        Overview.SetActive(hit.RowIndex);
        RevealLine(hit.RowIndex, hit.RightSide, hit.Start + 1);
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        var search = SearchForFocus(e.OriginalSource as DependencyObject);
        var button = search.Right ? RightSearchButton : LeftSearchButton;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && button.IsEnabled)
        {
            OpenSearch(search);
            e.Handled = true;
            return;
        }
        if (!search.Strip.IsVisible) return;
        if (e.Key == Key.Escape) CloseSearch(search, button);
        else if (e.Key == Key.F3 || (e.Key == Key.Enter && search.Input.IsKeyboardFocusWithin))
            MoveSearch(search, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        else return;
        e.Handled = true;
    }

    private PaneSearch SearchForFocus(DependencyObject? source)
    {
        for (var item = source; item is Visual; item = VisualTreeHelper.GetParent(item))
        {
            if (item == RightPane || item == RightEditor) return rightSearch;
            if (item == LeftPane || item == LeftEditor) return leftSearch;
        }
        return searchRight ? rightSearch : leftSearch;
    }
}
