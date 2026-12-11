using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private sealed record WorkTab(Control Page, string Key, Border Header, Button Title, Button Close, Control? ReturnTo, Action? Cleanup);

    private readonly List<WorkTab> workTabs = [];
    private Control? activeWorkspace;

    private bool ActivateWorkspace(string key)
    {
        var tab = workTabs.Find(item => item.Key == key);
        if (tab == null) return false;
        ShowWorkspace(tab.Page);
        return true;
    }

    private void AddWorkspace(Control page, string title, string key, Action? cleanup = null, bool activate = true)
    {
        var label = ToolEditorUi.Button(title, () => ShowWorkspace(page));
        label.Classes.Add("workspaceTitle");
        if (page is JournalPane journal)
        {
            ShowScopeOnFocus(label);
            EnableJournalTabRename(label, journal);
        }
        label.MaxWidth = 340;
        var close = ToolEditorUi.IconButton("Close", "Закрыть вкладку", () => CloseWorkspace(page));
        close.Classes.Add("workspaceClose");
        Grid.SetColumn(close, 1);
        var header = new Border
        {
            Classes = { "workspacePill" },
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,25"), Children = { label, close } }
        };
        workTabs.Add(new(page, key, header, label, close, activeWorkspace, cleanup));
        RenameWorkspace(page, title);
        page.IsVisible = false;
        ToolWorkspaces.Children.Add(page);
        WorkspaceTabItems.Children.Add(header);
        WorkspaceTabs.IsVisible = true;
        if (activate) ShowWorkspace(page);
    }

    private void RenameWorkspace(Control page, string title)
    {
        var tab = workTabs.Single(item => item.Page == page);
        tab.Title.Content = new TextBlock { Text = title, TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(tab.Title, title);
        AutomationProperties.SetName(tab.Title, title);
        AutomationProperties.SetName(tab.Close, "Закрыть вкладку «" + title + "»");
        ToolTip.SetTip(tab.Close, AutomationProperties.GetName(tab.Close));
    }

    private void ChangeWorkspaceKey(Control page, string key)
    {
        int index = workTabs.FindIndex(item => item.Page == page);
        workTabs[index] = workTabs[index] with { Key = key };
    }

    private void ShowJournalWorkspace(object? sender, RoutedEventArgs e) => ShowWorkspace(null);

    private void ShowWorkspace(Control? page)
    {
        if (activeWorkspace is SummaryPage previous && page != previous) previous.Observe(null);
        activeWorkspace = page;
        bool isJournal = page is null or JournalPane;
        RenameJournalMenu.IsEnabled = isJournal;
        if (isJournal) ActivateJournal(page as JournalPane);
        else if (page is SummaryPage summary) ActivateJournal(summary.OwnerPane);
        ToolWorkspaces.IsVisible = !isJournal;
        JournalToolbarBand.IsVisible = JournalWorkspace.IsVisible = JournalStatistics.IsVisible = isJournal;
        JournalTab.Classes.Set("current", page == null);
        foreach (var tab in workTabs)
        {
            bool selected = tab.Page == page;
            tab.Page.IsVisible = selected;
            tab.Header.Classes.Set("current", selected);
        }
        RefreshTrafficSummary();
    }

    private void CloseWorkspace(Control page)
    {
        if (page is JournalPane journal)
        {
            foreach (var child in workTabs.Select(item => item.Page).OfType<SummaryPage>()
                .Where(summary => summary.OwnerPane == journal).ToArray()) CloseWorkspace(child);
            if (journalPane == journal) ActivateJournal(null);
        }
        int index = workTabs.FindIndex(item => item.Page == page);
        if (index < 0) return;
        var tab = workTabs[index];
        workTabs.RemoveAt(index);
        tab.Cleanup?.Invoke();
        ToolWorkspaces.Children.Remove(page);
        WorkspaceTabItems.Children.Remove(tab.Header);
        if (comparisonPage == page) comparisonPage = null;
        if (activeWorkspace == page)
            ShowWorkspace(workTabs.Find(item => item.Page == tab.ReturnTo)?.Page);
        WorkspaceTabs.IsVisible = workTabs.Count != 0;
    }
}
