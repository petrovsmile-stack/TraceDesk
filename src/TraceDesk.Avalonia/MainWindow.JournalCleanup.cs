using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TraceDesk.Core;

using static TraceDesk.Avalonia.JournalFilters;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private bool cleaningJournal;

    private async void ClearJournal(object? sender, RoutedEventArgs e) => await ClearJournalAsync(includeSteps: false);

    private async void ClearJournalAndSteps(object? sender, RoutedEventArgs e) => await ClearJournalAsync(includeSteps: true);

    private async Task ClearJournalAsync(bool includeSteps)
    {
        if (cleaningJournal || closing || savingReproductionStep || openingReproductionSteps) return;
        cleaningJournal = true;
        ClearJournalButton.IsEnabled = JournalCleanupOptionsButton.IsEnabled = false;
        try
        {
            bool shared = workTabs.Any(tab => tab.Page is JournalPane);
            if (includeSteps || shared)
            {
                string title = includeSteps ? "Очистить журнал и шаги воспроизведения" : "Очистить общий журнал";
                string question = includeSteps ? "Удалить все записи журнала и шаги воспроизведения?" : "Удалить все записи журнала?";
                if (shared)
                {
                    int count = await Task.Run(() => session.Snapshot().Length);
                    question = $"В общем журнале сейчас записей: {count:N0}. Изменение затронет все вкладки.\n" + question;
                }
                if (!await Dialog(title, ToolEditorUi.Note(question), "Очистить")) return;
            }
            if (includeSteps)
            {
                await Task.Run(session.Clear);
                reproductionStepDraft = null;
                if (primaryJournalState != null) primaryJournalState = primaryJournalState with { Step = null };
                foreach (var pane in workTabs.Select(tab => tab.Page).OfType<JournalPane>())
                    pane.State = pane.State with { Step = null };
                ShowReproductionStep(null);
                Feedback.Text = "Журнал и шаги воспроизведения очищены.";
            }
            else
            {
                int count = await Task.Run(session.ClearJournalEntries);
                Feedback.Text = $"Удалено записей: {count:N0}";
            }
            RefreshJournal();
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
        finally
        {
            ClearJournalButton.IsEnabled = JournalCleanupOptionsButton.IsEnabled = true;
            cleaningJournal = false;
        }
    }

    private async void OpenJournalCleanup(object? sender, RoutedEventArgs e)
    {
        var selected = Journal.SelectedItems.OfType<Exchange>().ToArray();
        await ShowJournalCleanup(selected.Length == 1 ? selected[0] : null);
    }

    private async Task ShowJournalCleanup(Exchange? anchor)
    {
        if (cleaningJournal || closing) return;
        cleaningJournal = true;
        try
        {
            string scope = "По текущим фильтрам";
            string restrictions = "";
            if (viewedReproductionStep is { } step)
            {
                scope = "Записи текущего шага";
                restrictions = step.Name;
            }
            else
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(UrlSearch.Text)) parts.Add($"Поиск: «{UrlSearch.Text.Trim()}»");
                var filter = CurrentFilter();
                if (filter.ActiveMethod != 0) parts.Add(FilterMethods[filter.ActiveMethod]);
                if (filter.ReadActiveProtocols() is { Length: > 0 } protocols)
                    parts.Add("Протоколы: " + string.Join(", ", protocols));
                if (filter.ReadActiveStatuses() is { Length: > 0 } statuses)
                    parts.Add("Статусы: " + string.Join(", ", statuses.Select(status => FilterStatuses[status])));
                if (filter.ReadActiveResourceTypes() is { Length: > 0 } types)
                    parts.Add("Типы ресурсов: " + string.Join(", ", types.Select(type => FilterResourceTypes[type].Caption)));
                int conditions = filter.Groups.Sum(group => group.Conditions.Count(condition => condition.Active));
                if (conditions > 0) parts.Add($"Условия журнала: {conditions}");
                if (hosts.Count > 0) parts.Add("Хосты: " + string.Join(", ", hosts));
                if (selectedPaths.Count > 0) parts.Add("Пути: " + string.Join(", ", selectedPaths.Select(path => path.Host + path.Path)));
                if (selectedDevices.Count > 0) parts.Add(DescribeDevices());
                if (applications.Count > 0) parts.Add("Источники: " + string.Join(", ", applications.Select(source => source.DisplayName)));
                restrictions = string.Join(" · ", parts);
            }

            var dialog = new JournalCleanupWindow(session, anchor,
                restrictions.Length > 0 || viewedReproductionStep != null ? CreateFilter(throwOnExpired: true) : null,
                scope, restrictions, allowOutsideFilter: viewedReproductionStep == null);
            if (workTabs.Any(tab => tab.Page is JournalPane))
                dialog.Title = "Выборочная очистка общего журнала";
            if (anchor != null) Journal.ScrollIntoView(anchor, null);
            if (Bounds.Width > 670)
            {
                dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                dialog.Position = this.PointToScreen(new Point(Bounds.Width - dialog.Width - 20, 72));
            }
            if (await WindowChrome.ShowDialog<int?>(dialog, this, "Clear") is int count)
            {
                RefreshJournal();
                Feedback.Text = $"Удалено записей: {count:N0}";
            }
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
        finally { cleaningJournal = false; }
    }
}
