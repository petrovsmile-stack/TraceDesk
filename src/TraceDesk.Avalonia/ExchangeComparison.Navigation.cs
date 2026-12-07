using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class ExchangeComparison
{
    private readonly HashSet<int> expandedFolds = [];
    private bool rightFocused, syncingEditors;
    private bool keepDifferenceAfterSearch;
    private int[] sourceRows = [];
    private PaneSearch leftSearch = null!, rightSearch = null!;

    private sealed class PaneSearch(bool right, DiffText editor, Button open)
    {
        internal bool Right { get; } = right;
        internal DiffText Editor { get; } = editor;
        internal Button Open { get; } = open;
        internal Grid Strip { get; } = new() { IsVisible = false, Margin = new Thickness(6, 0, 6, 3), ColumnDefinitions = new("*,100,Auto,Auto,Auto") };
        internal TextBox Input { get; } = new() { Watermark = "Найти", Classes = { "input" }, MinWidth = 75 };
        internal TextBlock Position { get; } = new() { Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0) };
        internal DispatcherTimer Timer { get; } = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        internal Button Previous { get; set; } = null!;
        internal Button Next { get; set; } = null!;
        internal DiffSearchResults Hits { get; set; } = new("");
        internal CancellationTokenSource? Pending { get; set; }
        internal int Index { get; set; } = -1;
    }

    private void InitializeNavigation()
    {
        leftSearch = CreateSearch(LeftPane, LeftEditor, LeftSearchButton, false);
        rightSearch = CreateSearch(RightPane, RightEditor, RightSearchButton, true);
        ConnectEditor(LeftEditor, RightEditor);
        ConnectEditor(RightEditor, LeftEditor);
        Overview.Jump += index =>
        {
            RevealLine(index, Rows[index].LeftText == null);
            UpdateDifferenceNavigation();
        };
        LeftEditor.TextArea.TextView.VisualLinesChanged += (_, _) => UpdateDifferenceNavigation();
        LeftEditor.TextArea.TextView.ScrollOffsetChanged += (_, _) => UpdateDifferenceNavigation();
        AddHandler(KeyDownEvent, SearchKeyDown, RoutingStrategies.Tunnel);
    }

    private void ConnectEditor(DiffText editor, DiffText other)
    {
        editor.GotFocus += (_, _) => rightFocused = editor.RightSide;
        editor.ToggleFold += ToggleFold;
        editor.AddHandler(PointerWheelChangedEvent, (_, _) => keepDifferenceAfterSearch = false, RoutingStrategies.Tunnel);
        editor.AddHandler(PointerPressedEvent, (_, _) => keepDifferenceAfterSearch = false, RoutingStrategies.Tunnel);
        editor.TextArea.TextView.ScrollOffsetChanged += (_, _) =>
        {
            if (syncingEditors) return;
            var source = editor.TextArea.TextView;
            double offset = source.VerticalOffset;
            var view = other.TextArea.TextView;
            if (editor.WordWrap && editor.Document is { } document && other.Document?.LineCount == document.LineCount)
            {
                var line = source.GetDocumentLineByVisualTop(offset);
                var targetTop = view.GetVisualTopByDocumentLine(line.LineNumber);
                var withinLine = Math.Max(0, offset - source.GetVisualTopByDocumentLine(line.LineNumber));
                if (line.NextLine is { } next)
                    withinLine = Math.Min(withinLine, Math.Max(0, view.GetVisualTopByDocumentLine(next.LineNumber) - targetTop - 1));
                offset = targetTop + withinLine;
            }
            if (Math.Abs(offset - view.VerticalOffset) < .5) return;
            syncingEditors = true;
            try { ((ILogicalScrollable)view).Offset = new Vector(view.HorizontalOffset, offset); }
            finally { syncingEditors = false; }
        };
    }

    private PaneSearch CreateSearch(StackPanel pane, DiffText editor, Button open, bool right)
    {
        var search = new PaneSearch(right, editor, open);
        search.Position.Bind(TextBlock.FontSizeProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SecondaryFontSize"));
        search.Timer.Tick += (_, _) => RefreshSearch(search);
        string side = right ? "справа" : "слева";
        string modifier = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
        ToolTip.SetTip(open, $"Поиск {side} ({modifier}F)");
        pane.GotFocus += (_, _) => rightFocused = right;
        AutomationProperties.SetName(search.Input, $"Найти {side}");
        search.Input.TextChanged += (_, _) => ScheduleSearch(search);
        search.Strip.Children.Add(search.Input);
        Grid.SetColumn(search.Position, 1);
        search.Strip.Children.Add(search.Position);
        search.Previous = SearchButton("↑", $"Предыдущее совпадение {side}", 2, () => MoveSearch(search, -1));
        search.Next = SearchButton("↓", $"Следующее совпадение {side}", 3, () => MoveSearch(search, 1));
        SearchButton("×", $"Закрыть поиск {side}", 4, () => CloseSearch(search));
        search.Previous.IsEnabled = search.Next.IsEnabled = false;
        pane.Children.Add(search.Strip);
        return search;

        Button SearchButton(string glyph, string title, int column, Action action)
        {
            var button = new Button { Content = glyph, Classes = { "tool", "diffAction" } };
            AutomationProperties.SetName(button, title);
            ToolTip.SetTip(button, title);
            Grid.SetColumn(button, column);
            button.Click += (_, _) => action();
            search.Strip.Children.Add(button);
            return button;
        }
    }

    private void DisplayRows()
    {
        var rows = Rows;
        Overview.Update(rows);
        if (Overview.Active < 0) keepDifferenceAfterSearch = false;
        DifferenceNavigation.IsVisible = Overview.HasChanges;
        bool onlyChanges = Mode == ComparisonMode.Differences;
        bool fold = Mode == ComparisonMode.Context;
        var changedKeys = rows.Where(row => row.Changed && row.ElementScope >= 0).Select(row => row.ElementScope).ToHashSet();
        if (!fold && changedKeys.Count == 0)
        {
            ShowRows(onlyChanges ? rows.Where(row => row.Changed).ToArray() : rows);
            return;
        }

        var visible = new List<ComparedLine>();
        var folds = comparison?.Folds ?? [];
        int group = -1;
        for (int i = 0, foldIndex = 0; i < rows.Count;)
        {
            if (onlyChanges && !rows[i].Changed) { i++; continue; }
            if (fold && foldIndex < folds.Count && folds[foldIndex].Start == i)
            {
                var range = folds[foldIndex++];
                bool expanded = expandedFolds.Contains(range.Start);
                visible.Add(new(null, null, null, null)
                {
                    FoldStart = range.Start,
                    FoldCount = range.End - range.Start,
                    FoldExpanded = expanded,
                    LeftFoldPath = leftSyntax.FoldPaths.GetValueOrDefault(range.End),
                    RightFoldPath = rightSyntax.FoldPaths.GetValueOrDefault(range.End)
                });
                if (!expanded) { i = range.End; continue; }
            }
            var row = rows[i++];
            if (group != row.ElementScope)
            {
                group = row.ElementScope;
                if (changedKeys.Contains(group))
                    visible.Add(new(null, null, null, null) { GroupLabel = row.ElementKey, ElementScope = group });
            }
            visible.Add(row);
        }
        ShowRows(visible);
    }

    private void ShowRows(IReadOnlyList<ComparedLine> visible)
    {
        var original = Rows;
        sourceRows = new int[visible.Count];
        for (int i = 0, index = 0; i < visible.Count; i++)
        {
            var row = visible[i];
            if (row.IsFold) sourceRows[i] = row.FoldStart;
            else if (row.GroupLabel != null) sourceRows[i] = index;
            else
            {
                while (index < original.Count && !ReferenceEquals(original[index], row)) index++;
                sourceRows[i] = index++;
            }
        }
        syncingEditors = true;
        try
        {
            LeftEditor.SetRows(visible, leftSyntax);
            RightEditor.SetRows(visible, rightSyntax);
        }
        finally { syncingEditors = false; }
        UpdateDifferenceNavigation();
        RestoreHighlight(leftSearch);
        RestoreHighlight(rightSearch);
    }

    private void RestoreHighlight(PaneSearch search)
    {
        if (search.Index < 0 || search.Index >= search.Hits.Count) return;
        var (row, start, length) = search.Hits[search.Index];
        if (row < Rows.Count && VisibleIndex(Rows[row]) is >= 0 and var visible)
            search.Editor.MarkSearch(visible, start, length);
    }

    private int VisibleIndex(ComparedLine row)
    {
        var visible = LeftEditor.Rows;
        for (int i = 0; i < visible.Count; i++)
            if (ReferenceEquals(visible[i], row)) return i;
        return -1;
    }

    private void ToggleFold(ComparedLine marker)
    {
        if (!expandedFolds.Add(marker.FoldStart)) expandedFolds.Remove(marker.FoldStart);
        DisplayRows();
        var updated = LeftEditor.Rows.FirstOrDefault(row => row.IsFold && row.FoldStart == marker.FoldStart);
        if (updated != null) LeftEditor.GoToRow(VisibleIndex(updated));
    }

    private void RevealLine(int index, bool right, int column = 1)
    {
        var row = Rows[index];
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

    private void MoveDifference(object? sender, RoutedEventArgs e) => MoveDifference(sender == PreviousDifference ? -1 : 1);

    private int? VisibleAnchor()
    {
        if (keepDifferenceAfterSearch && Overview.Active >= 0) return null;
        var view = LeftEditor.TextArea.TextView;
        if (!view.VisualLinesValid || view.VisualLines.Count == 0) return null;
        int first = view.VisualLines[0].FirstDocumentLine.LineNumber - 1;
        int last = view.VisualLines[^1].LastDocumentLine.LineNumber - 1;
        if ((uint)last >= (uint)sourceRows.Length || first < 0) return null;
        if (Overview.Active >= sourceRows[first] && Overview.Active <= sourceRows[last]) return null;
        return sourceRows[first];
    }

    private void MoveDifference(int delta)
    {
        int? anchor = VisibleAnchor();
        keepDifferenceAfterSearch = false;
        Overview.MoveChange(delta, anchor);
    }

    private void UpdateDifferenceNavigation()
    {
        if (syncingEditors) return;
        int ordinal = Overview.ActiveOrdinal;
        var active = ordinal > 0 ? Rows[Overview.Active] : null;
        LeftEditor.MarkDifference(active);
        RightEditor.MarkDifference(active);
        DifferencePosition.Text = ordinal > 0
            ? $"Изменение {ordinal} из {Overview.Count}" : $"Изменений: {Overview.Count}";
        int? anchor = VisibleAnchor();
        PreviousDifference.IsEnabled = Overview.Target(-1, anchor) >= 0;
        NextDifference.IsEnabled = Overview.Target(1, anchor) >= 0;
    }

    private void OpenSearch(object? sender, RoutedEventArgs e) => OpenSearch(sender == RightSearchButton ? rightSearch : leftSearch);

    private void OpenSearch(PaneSearch search)
    {
        rightFocused = search.Right;
        if (!search.Strip.IsVisible)
        {
            search.Strip.IsVisible = true;
            ScheduleSearch(search);
        }
        search.Input.Focus();
        search.Input.SelectAll();
    }

    private void CloseSearch(PaneSearch search)
    {
        search.Strip.IsVisible = false;
        ScheduleSearch(search);
        search.Open.Focus();
    }

    private void StopSearch()
    {
        foreach (var search in new[] { leftSearch, rightSearch })
        {
            search.Timer.Stop();
            search.Pending?.Cancel();
        }
    }

    private void ScheduleSearch()
    {
        ScheduleSearch(leftSearch);
        ScheduleSearch(rightSearch);
    }

    private static void ScheduleSearch(PaneSearch search)
    {
        search.Timer.Stop();
        search.Pending?.Cancel();
        search.Hits = new("");
        search.Index = -1;
        search.Editor.ClearSearch();
        search.Position.Text = "";
        search.Previous.IsEnabled = search.Next.IsEnabled = false;
        if (search.Strip.IsVisible && !string.IsNullOrEmpty(search.Input.Text)) search.Timer.Start();
    }

    private async void RefreshSearch(PaneSearch search)
    {
        search.Timer.Stop();
        if (!search.Strip.IsVisible || search.Input.Text is not { Length: > 0 } query) return;
        var rows = Rows;
        bool changesOnly = Mode == ComparisonMode.Differences;
        using var work = new CancellationTokenSource();
        search.Pending = work;
        try
        {
            var hits = await Task.Run(() => DiffSearchResults.Find(rows, search.Right, changesOnly, query, work.Token), work.Token);
            if (work.IsCancellationRequested) return;
            search.Hits = hits;
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { return; }
        finally { if (search.Pending == work) search.Pending = null; }
        if (search.Hits.Count == 0) { search.Position.Text = "Нет совпадений"; return; }
        search.Previous.IsEnabled = search.Next.IsEnabled = true;
        MoveSearch(search, 1, navigate: rightFocused == search.Right);
    }

    private void MoveSearch(PaneSearch search, int delta, bool navigate = true)
    {
        int count = search.Hits.Count;
        if (count == 0) return;
        search.Index = (search.Index + delta + count) % count;
        var (row, start, _) = search.Hits[search.Index];
        RestoreHighlight(search);
        search.Position.Text = $"{search.Index + 1} из {count}";
        if (!navigate) return;
        rightFocused = search.Right;
        keepDifferenceAfterSearch = Overview.Active >= 0;
        RevealLine(row, search.Right, start + 1);
        UpdateDifferenceNavigation();
    }

    private void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        var visuals = (e.Source as Visual)?.GetSelfAndVisualAncestors().ToArray() ?? [];
        var search = visuals.Contains(RightPane) || visuals.Contains(RightEditor) ? rightSearch
            : visuals.Contains(LeftPane) || visuals.Contains(LeftEditor) ? leftSearch
            : rightFocused ? rightSearch : leftSearch;
        var findModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.Key == Key.F && e.KeyModifiers == findModifier && search.Open.IsEnabled)
            OpenSearch(search);
        else if (search.Strip.IsVisible && e.Key == Key.Escape)
            CloseSearch(search);
        else if (search.Strip.IsVisible && (e.Key == Key.F3 || (e.Key == Key.Enter && search.Input.IsFocused)))
            MoveSearch(search, e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        else if ((owner?.Shortcut(e, "previous") == true || owner?.Shortcut(e, "next") == true) &&
                 Overview.HasChanges && !Side.IsDropDownOpen && !Section.IsDropDownOpen && !visuals.Any(item => item is TextBox))
            MoveDifference(owner?.Shortcut(e, "previous") == true ? -1 : 1);
        else return;
        e.Handled = true;
    }
}
