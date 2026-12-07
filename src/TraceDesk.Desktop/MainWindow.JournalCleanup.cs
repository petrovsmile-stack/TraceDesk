using System.Windows;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private bool cleaningJournal;

    private async void ClearJournal(object sender, RoutedEventArgs e)
    {
        if (cleaningJournal || closing) return;
        cleaningJournal = true;
        ClearJournalButton.IsEnabled = JournalCleanupOptionsButton.IsEnabled = ClearLogItem.IsEnabled = false;
        try
        {
            int count = await Task.Run(session.ClearJournalEntries);
            RefreshEntries();
            UpdateJournalSize();
            ShowJournalCleanupResult(count);
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
        finally
        {
            ClearJournalButton.IsEnabled = JournalCleanupOptionsButton.IsEnabled = ClearLogItem.IsEnabled = true;
            cleaningJournal = false;
        }
    }

    private void OpenJournalCleanup(object sender, RoutedEventArgs e)
    {
        if (appliedUrlSearch != Search.Text) ApplyUrlSearch();
        var selected = Journal.SelectedItems.OfType<Exchange>().ToArray();
        ShowJournalCleanup(selected.Length == 1 ? selected[0] : null);
    }

    private void ShowJournalCleanup(Exchange? anchor) => Run(() =>
    {
        if (cleaningJournal || closing) return;
        cleaningJournal = true;
        try
        {
            string search = appliedUrlSearch;
            var hosts = new HashSet<string>(selectedHosts, selectedHosts.Comparer);
            var paths = new Dictionary<string, string>(selectedPaths, selectedPaths.Comparer);
            var applications = new HashSet<JournalSource>(selectedApplications, selectedApplications.Comparer);
            string? method = methodPaused ? null : journalMethod;
            int status = statusPaused ? 0 : journalStatusClass;
            var groups = filterGroups.Select(group => group with { Conditions = [.. group.Conditions] }).ToArray();
            var parts = new List<string>();
            if (search.Length > 0) parts.Add($"Поиск: «{search}»");
            if (hosts.Count > 0) parts.Add("Хосты и пути: " + string.Join(", ", hosts.Select(host => host + paths.GetValueOrDefault(host))));
            if (applications.Count > 0) parts.Add("Источники: " + string.Join(", ", applications.Select(source => source.DisplayName)));
            if (method != null) parts.Add(method);
            if (status != 0) parts.Add($"Статус: {status}xx");
            if (groups.Any(group => group.Conditions.Any(condition => condition.IsActive))) parts.Add("Условия журнала");

            Func<Exchange, bool>? matches = parts.Count == 0 ? null
                : row => MatchesJournalView(row, search, hosts, paths, applications, method, status, groups);
            if (anchor != null) Journal.ScrollIntoView(anchor);
            int? count = JournalCleanupDialog.Show(this, session, anchor, matches, string.Join(" · ", parts));
            if (count.HasValue)
            {
                RefreshEntries();
                UpdateJournalSize();
                ShowJournalCleanupResult(count.Value);
            }
        }
        finally { cleaningJournal = false; }
    });

    private void ShowJournalCleanupResult(int count) => Feedback.Text = $"Удалено записей: {count:N0}";
}
