using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace TraceDesk.Desktop;

public partial class ExchangeComparison
{
    private readonly HashSet<int> expandedFolds = [];
    private readonly List<DiffSearchHit> searchHits = [];
    private DispatcherTimer findTimer = null!;
    private int searchIndex = -1;

    public static readonly DependencyProperty ActiveSearchHitProperty = DependencyProperty.Register(
        nameof(ActiveSearchHit), typeof(object), typeof(ExchangeComparison));
    public object? ActiveSearchHit => GetValue(ActiveSearchHitProperty);

    private void InitializeNavigation()
    {
        findTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
        findTimer.Tick += (_, _) => RefreshSearch();
        Overview.Jump += index => RevealLine(index, rows[index].LeftText == null);
        Unloaded += (_, _) => findTimer.Stop();
    }

    private void DisplayRows()
    {
        Overview.Update(rows);
        bool onlyChanges = ChangesOnly.IsChecked == true;
        bool fold = !onlyChanges && CollapseUnchanged.IsChecked == true;
        CollapseUnchanged.IsEnabled = !onlyChanges;
        var changedKeys = rows.Where(row => row.Changed && row.ElementScope >= 0)
            .Select(row => row.ElementScope).ToHashSet();
        if (!fold && changedKeys.Count == 0)
        {
            Lines.ItemsSource = onlyChanges ? rows.Where(row => row.Changed) : rows;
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

        for (int i = 0; i < rows.Count;)
        {
            if (onlyChanges && !rows[i].Changed) { i++; continue; }
            if (!fold || rows[i].Changed) { Add(rows[i++]); continue; }
            int end = i + 1;
            while (end < rows.Count && !rows[end].Changed && rows[end].ElementScope == rows[i].ElementScope) end++;
            const int context = 2;
            int startHidden = i + context, endHidden = end - context;
            if (endHidden - startHidden >= 3)
            {
                while (i < startHidden) Add(rows[i++]);
                bool expanded = expandedFolds.Contains(startHidden);
                visible.Add(new(null, null, null, null) { FoldStart = startHidden, FoldCount = endHidden - startHidden, FoldExpanded = expanded });
                if (!expanded) i = endHidden;
            }
            while (i < end) Add(rows[i++]);
        }
        Lines.ItemsSource = visible;
    }

    private void ToggleFold(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not ComparedLine { IsFold: true } marker) return;
        if (!expandedFolds.Add(marker.FoldStart)) expandedFolds.Remove(marker.FoldStart);
        DisplayRows();
        var updated = Lines.Items.OfType<ComparedLine>().FirstOrDefault(row => row.IsFold && row.FoldStart == marker.FoldStart);
        if (updated != null) Lines.ScrollIntoView(updated);
    }

    private void RevealLine(int index, bool right)
    {
        var row = rows[index];
        if (!Lines.Items.Contains(row))
        {
            var marker = Lines.Items.OfType<ComparedLine>().FirstOrDefault(line => line.IsFold &&
                index >= line.FoldStart && index < line.FoldStart + line.FoldCount);
            if (marker == null) return;
            expandedFolds.Add(marker.FoldStart);
            DisplayRows();
        }
        var column = right ? RightColumn : LeftColumn;
        Lines.ScrollIntoView(row, column);
        Lines.CurrentCell = new DataGridCellInfo(row, column);
    }

    private void OpenSearch(object sender, RoutedEventArgs e)
    {
        if (SearchStrip.Visibility != Visibility.Visible)
        {
            SearchStrip.Visibility = Visibility.Visible;
            ScheduleSearch();
        }
        FindText.Focus();
        FindText.SelectAll();
    }

    private void CloseSearch(object sender, RoutedEventArgs e)
    {
        SearchStrip.Visibility = Visibility.Collapsed;
        ScheduleSearch();
        Lines.Focus();
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e) => ScheduleSearch();

    private void ScheduleSearch()
    {
        if (findTimer == null) return;
        findTimer.Stop();
        searchHits.Clear();
        searchIndex = -1;
        ClearValue(ActiveSearchHitProperty);
        SearchPosition.Text = "";
        FindPrevious.IsEnabled = FindNext.IsEnabled = false;
        if (SearchStrip.IsVisible && FindText.Text.Length > 0) findTimer.Start();
    }

    private void RefreshSearch()
    {
        findTimer.Stop();
        string query = FindText.Text;
        if (!SearchStrip.IsVisible || query.Length == 0) return;
        bool onlyChanges = ChangesOnly.IsChecked == true;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (onlyChanges && !row.Changed) continue;
            AddMatches(row.LeftText, i, false);
            AddMatches(row.RightText, i, true);
        }
        void AddMatches(string? text, int row, bool right)
        {
            if (text == null) return;
            int start = 0;
            while ((start = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                searchHits.Add(new(row, right, start, query.Length));
                start += query.Length;
            }
        }
        if (searchHits.Count == 0) { SearchPosition.Text = "Нет совпадений"; return; }
        FindPrevious.IsEnabled = FindNext.IsEnabled = true;
        MoveSearch(1);
    }

    private void PreviousMatch(object sender, RoutedEventArgs e) => MoveSearch(-1);
    private void NextMatch(object sender, RoutedEventArgs e) => MoveSearch(1);

    private void MoveSearch(int delta)
    {
        if (searchHits.Count == 0) return;
        searchIndex = (searchIndex + delta + searchHits.Count) % searchHits.Count;
        var hit = searchHits[searchIndex];
        SetValue(ActiveSearchHitProperty, KeyValuePair.Create(rows[hit.RowIndex], hit));
        SearchPosition.Text = $"{searchIndex + 1} из {searchHits.Count}";
        Overview.SetActive(hit.RowIndex);
        RevealLine(hit.RowIndex, hit.RightSide);
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenSearch(sender, e);
            e.Handled = true;
            return;
        }
        if (SearchStrip.Visibility != Visibility.Visible) return;
        if (e.Key == Key.Escape) CloseSearch(sender, e);
        else if (e.Key == Key.F3 || (e.Key == Key.Enter && FindText.IsKeyboardFocusWithin))
            MoveSearch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        else return;
        e.Handled = true;
    }
}
