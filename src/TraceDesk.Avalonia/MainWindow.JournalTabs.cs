using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Core;
using static TraceDesk.Avalonia.JournalFilters;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private sealed record JournalState(string Search, string HostSearch, JournalFilterSet Filter, string? SetName,
        string[] Hosts, (string Host, string Path)[] Paths, JournalSource[] Apps, ReproductionStep? Step,
        bool AutoScroll, long[] Selection, long? Anchor, DataGridSortDescription[] Sort);

    private sealed class JournalPane(int number, JournalState state) : Border
    {
        internal int Number { get; } = number;
        internal string Title { get; set; } = $"Журнал {number}";
        internal JournalState State { get; set; } = state;
    }

    private JournalPane? journalPane;
    private string primaryJournalTitle = "Журнал";
    private JournalState? primaryJournalState;
    private JournalState? pendingJournalRestore;
    private int nextJournalNumber = 2;
    private bool switchingJournal;
    private string publishedJournalScope = "Все записи";

    private string DescribeJournalScope()
    {
        if (viewedReproductionStep is { } step)
            return $"Шаг: {step.Name}\nХост: {ReproductionStepHost(step.Host)}\nВремя: {step.Start.ToLocalTime():dd.MM.yyyy HH:mm:ss} – {step.End.ToLocalTime():dd.MM.yyyy HH:mm:ss}";
        string conditions = DescribeJournalRestrictions();
        return conditions.Length == 0 ? "Все записи" : conditions;
    }

    private void PublishJournalScope(string description)
    {
        publishedJournalScope = description;
        var title = journalPane?.Title ?? primaryJournalTitle;
        var button = journalPane == null ? JournalTab : workTabs.FirstOrDefault(tab => tab.Page == journalPane)?.Title;
        if (button == null) return;
        AutomationProperties.SetHelpText(button, description);
        ToolTip.SetTip(button, title + Environment.NewLine + description);
    }

    private static void ShowScopeOnFocus(Button title)
    {
        title.GotFocus += (_, e) =>
        {
            if (e.NavigationMethod is global::Avalonia.Input.NavigationMethod.Tab or global::Avalonia.Input.NavigationMethod.Directional)
                ToolTip.SetIsOpen(title, true);
        };
        title.LostFocus += (_, _) => ToolTip.SetIsOpen(title, false);
    }

    private void EnableJournalTabRename(Button title, JournalPane? pane)
    {
        title.DoubleTapped += async (_, e) =>
        {
            e.Handled = true;
            ShowWorkspace(pane);
            await RenameJournalTab(pane);
        };
    }

    private async void RenameJournal(object? sender, RoutedEventArgs e)
    {
        if (activeWorkspace is null or JournalPane)
            await RenameJournalTab(activeWorkspace as JournalPane);
    }

    private async Task RenameJournalTab(JournalPane? pane)
    {
        var input = ToolEditorUi.Input(pane?.Title ?? primaryJournalTitle, "Название вкладки");
        input.MaxLength = 100;
        input.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => { input.Focus(); input.SelectAll(); });
        if (!await Dialog("Переименовать вкладку журнала", input, "Переименовать",
                validate: () => !string.IsNullOrWhiteSpace(input.Text))) return;
        string title = input.Text!.Trim();
        if (pane == null)
        {
            primaryJournalTitle = title;
            JournalTab.Content = title;
            AutomationProperties.SetName(JournalTab, title);
        }
        else
        {
            pane.Title = title;
            RenameWorkspace(pane, title);
        }
        PublishJournalScope(publishedJournalScope);
        foreach (var summary in workTabs.Select(item => item.Page).OfType<SummaryPage>().Where(page => page.OwnerPane == pane))
            RenameWorkspace(summary, "Сводка · " + title);
    }

    private JournalState ReadJournalState()
    {
        var viewport = Journal.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        var anchor = viewport?.GetVisualDescendants().OfType<DataGridRow>()
            .Where(row => row.IsVisible && row.TranslatePoint(default, viewport) is { } top &&
                top.Y < viewport.Bounds.Height && top.Y + row.Bounds.Height > 0)
            .OrderBy(row => row.Index).Select(row => (row.DataContext as Exchange)?.Id).FirstOrDefault();
        return new(UrlSearch.Text ?? "", HostSearch.Text ?? "", CurrentFilter(), journalConfig.AppliedFilterSetName,
            hosts.ToArray(), selectedPaths.ToArray(), applications.ToArray(), viewedReproductionStep,
            AutoScroll.IsChecked == true, Journal.SelectedItems.OfType<Exchange>().Select(row => row.Id).ToArray(),
            anchor, Journal.CollectionView?.SortDescriptions.ToArray() ?? []);
    }

    private void AddJournalTab(object? sender, RoutedEventArgs e)
    {
        var pane = new JournalPane(nextJournalNumber++, pendingJournalRestore ?? ReadJournalState());
        AddWorkspace(pane, pane.Title, $"journal-{pane.Number}");
    }

    private void ActivateJournal(JournalPane? pane)
    {
        if (pane == journalPane) return;
        var previous = pendingJournalRestore ?? ReadJournalState();
        if (journalPane == null) primaryJournalState = previous; else journalPane.State = previous;
        var state = pane?.State ?? primaryJournalState!;
        journalPane = pane;
        pendingJournalRestore = state;
        switchingJournal = true;
        try
        {
            UrlSearch.Text = state.Search;
            HostSearch.Text = state.HostSearch;
            hosts.Clear(); hosts.UnionWith(state.Hosts);
            selectedPaths.Clear(); selectedPaths.UnionWith(state.Paths);
            applications.Clear(); applications.UnionWith(state.Apps);
            viewedReproductionStep = state.Step;
            reproductionStepViewReady = false;
            AutoScroll.IsChecked = state.AutoScroll;
            UpdateReproductionStepPanel();
            RefreshSources();
            Journal.SelectedItems.Clear();
            Journal.ItemsSource = visibleEntries = new([]);
            ApplyFilterSet(state.Filter, state.SetName);
        }
        finally { switchingJournal = false; }
    }

    private void RestoreJournalPosition(JournalState state)
    {
        foreach (long id in state.Selection)
            if (entries.TryGetValue(id, out var item) && visibleEntries.ContainsSorted(item)) Journal.SelectedItems.Add(item);
        if (state.Anchor is not long anchor) return;
        var pane = journalPane;
        Dispatcher.UIThread.Post(() =>
        {
            if (closing || journalPane != pane || !entries.TryGetValue(anchor, out var row) ||
                !visibleEntries.ContainsSorted(row) || Journal.CollectionView is not DataGridCollectionView { Count: > 0 } view) return;
            Journal.UpdateLayout();
            // ScrollIntoView approaches from the bottom so that the anchor returns to the top of the viewport.
            Journal.ScrollIntoView(view.GetItemAt(view.Count - 1), null);
            Journal.UpdateLayout();
            Journal.ScrollIntoView(row, null);
        }, DispatcherPriority.Loaded);
    }
}
