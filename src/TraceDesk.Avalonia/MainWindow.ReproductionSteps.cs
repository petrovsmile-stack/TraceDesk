using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private sealed record StepDraft(DateTimeOffset Start, string? Host, DateTimeOffset? End = null, string? Name = null);

    private StepDraft? reproductionStepDraft;
    private ReproductionStep? viewedReproductionStep;
    private bool savingReproductionStep;
    private bool openingReproductionSteps;
    private bool reproductionStepViewReady;

    private static string ReproductionStepHost(string? host) => host ?? "Все хосты";
    private string FinishReproductionStepLabel => reproductionStepDraft?.End == null ? "Завершить шаг" : "Сохранить шаг";

    private void OpenReproductionStepCommands(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        AddReproductionStepCommands(menu.Items);
        FlyoutBase.SetAttachedFlyout(ReproductionStepsButton, menu);
        menu.ShowAt(ReproductionStepsButton);
    }

    private void AddReproductionStepCommands(ItemCollection items)
    {
        if (reproductionStepDraft == null)
        {
            var selected = hosts.Concat(selectedPaths.Select(path => path.Host))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (selected.Length == 0)
                items.Add(Command("Начать шаг", () => BeginReproductionStep(null), "Play"));
            else
            {
                var start = new MenuItem { Header = "Начать шаг" };
                start.Items.Add(Command("Все хосты", () => BeginReproductionStep(null), ""));
                foreach (string host in selected)
                    start.Items.Add(Command(host, () => BeginReproductionStep(host), ""));
                items.Add(start);
            }
            items.Add(Command("Открыть шаг…", OpenReproductionStepList));
        }
        else
        {
            items.Add(Command(FinishReproductionStepLabel, SaveReproductionStep));
            items.Add(Command("Отменить шаг", CancelStepDraft, "Close"));
        }
    }

    private void BeginReproductionStep(string? host)
    {
        if (reproductionStepDraft != null) return;
        reproductionStepDraft = new(DateTimeOffset.Now, host);
        ShowReproductionStep(null);
    }

    private async void FinishReproductionStep(object? sender, RoutedEventArgs e) => await SaveReproductionStep();

    private async Task SaveReproductionStep()
    {
        if (reproductionStepDraft is not { } draft || savingReproductionStep) return;
        var end = draft.End ?? DateTimeOffset.Now;
        if (end < draft.Start)
        {
            Feedback.Text = "Время компьютера изменилось. Отмените шаг и начните заново.";
            return;
        }

        string suggestedName = $"Шаг {draft.Start.ToLocalTime():dd.MM HH:mm:ss}";
        reproductionStepDraft = draft = draft with { End = end };
        UpdateReproductionStepPanel();
        var name = Input(draft.Name ?? suggestedName, "Название шага");
        name.MaxLength = 120;
        if (!await Dialog("Сохранить шаг воспроизведения", name, "Сохранить")) return;

        string title = string.IsNullOrWhiteSpace(name.Text) ? suggestedName : name.Text.Trim();
        reproductionStepDraft = draft with { Name = title };
        var step = new ReproductionStep(title, draft.Start, end, draft.Host);
        savingReproductionStep = true;
        UpdateReproductionStepPanel();
        try
        {
            await Task.Run(() => session.AddReproductionStep(step));
            reproductionStepDraft = null;
            if (!closing) ShowReproductionStep(step);
        }
        catch (Exception ex) { Feedback.Text = $"Не удалось сохранить шаг. {ex.Message}"; }
        finally
        {
            savingReproductionStep = false;
            UpdateReproductionStepPanel();
        }
    }

    private void CancelReproductionStep(object? sender, RoutedEventArgs e) => CancelStepDraft();

    private void CancelStepDraft()
    {
        if (savingReproductionStep) return;
        reproductionStepDraft = null;
        UpdateReproductionStepPanel();
    }

    private async Task OpenReproductionStepList()
    {
        if (openingReproductionSteps) return;
        openingReproductionSteps = true;
        UpdateReproductionStepPanel();
        try
        {
            var steps = await Task.Run(session.ReadReproductionSteps);
            if (closing) return;
            if (steps.Length == 0)
            {
                await Dialog("Шаги воспроизведения", new TextBlock { Text = "Сохранённых шагов пока нет." });
                return;
            }

            var rows = new ListBox
            {
                MinWidth = 390, MaxWidth = 620, MaxHeight = 340,
                ItemsSource = steps.Select(step =>
                    $"{step.Name} · {step.Start.ToLocalTime():dd.MM.yyyy HH:mm:ss} · {ReproductionStepHost(step.Host)}").ToArray(),
                SelectedIndex = 0
            };
            if (await Dialog("Шаги воспроизведения", rows, "Открыть", validate: () => rows.SelectedIndex >= 0))
                ShowReproductionStep(steps[rows.SelectedIndex]);
        }
        catch (Exception ex) { Feedback.Text = $"Не удалось открыть список шагов. {ex.Message}"; }
        finally
        {
            openingReproductionSteps = false;
            UpdateReproductionStepPanel();
        }
    }

    private void CloseReproductionStep(object? sender, RoutedEventArgs e) => ShowReproductionStep(null);

    private void ShowReproductionStep(ReproductionStep? step)
    {
        bool changed = viewedReproductionStep != step;
        viewedReproductionStep = step;
        if (changed) reproductionStepViewReady = false;
        UpdateReproductionStepPanel();
        UpdateSearchCommands();
        if (changed) ApplyFilters();
    }

    private void UpdateReproductionStepPanel()
    {
        bool viewing = viewedReproductionStep != null;
        bool drafting = reproductionStepDraft != null;
        ReproductionStepPanel.IsVisible = viewing || drafting;
        FinishReproductionStepButton.IsVisible = CancelReproductionStepButton.IsVisible = drafting;
        FinishReproductionStepButton.IsEnabled = CancelReproductionStepButton.IsEnabled = !savingReproductionStep;
        ReproductionStepsButton.IsEnabled = !savingReproductionStep && !openingReproductionSteps;
        FinishReproductionStepButton.Content = FinishReproductionStepLabel;
        CloseReproductionStepButton.IsVisible = viewing;
        ExportHarMenu.Header = viewing ? "Экспорт шага в HAR…" : "Экспорт всего журнала в HAR…";
        JournalSearchRegion.IsEnabled = FilterTagRegion.IsEnabled = FilterButton.IsEnabled = FilterSetsButton.IsEnabled = !viewing;
        HostSearchRegion.IsEnabled = AllHostsButton.IsEnabled = HostChoices.IsEnabled = Devices.IsEnabled = Applications.IsEnabled = !viewing;
        if (viewedReproductionStep is { } step)
        {
            ReproductionStepTitle.Text = step.Name;
            ReproductionStepScope.Text = $"По времени и хосту · {ReproductionStepHost(step.Host)} · " +
                $"{step.Start.ToLocalTime():HH:mm:ss}–{step.End.ToLocalTime():HH:mm:ss}";
        }
        else if (reproductionStepDraft is { } draft)
        {
            ReproductionStepTitle.Text = draft.End == null ? "Шаг начат" : "Шаг завершён";
            ReproductionStepScope.Text = $"{ReproductionStepHost(draft.Host)} · начало в {draft.Start.ToLocalTime():HH:mm:ss}";
        }
        ToolTip.SetTip(ReproductionStepTitle, ReproductionStepTitle.Text);
        ToolTip.SetTip(ReproductionStepScope, ReproductionStepScope.Text);
        UpdateReproductionStepRows();
    }

    private void UpdateReproductionStepRows()
    {
        bool viewing = viewedReproductionStep != null;
        Journal.IsEnabled = !viewing || reproductionStepViewReady;
        if (viewing && !reproductionStepViewReady) EmptyJournalState.IsVisible = false;
        ExportReproductionStepButton.IsVisible = viewing && reproductionStepViewReady && visibleEntries.Count != 0;
        ExportHarMenu.IsEnabled = !viewing || ExportReproductionStepButton.IsVisible;
    }

    private async void ExportReproductionStep(object? sender, RoutedEventArgs e) => await ExportReproductionStepRows();

    private Task ExportReproductionStepRows() => viewedReproductionStep != null && reproductionStepViewReady && visibleEntries.Count != 0
        ? ExportHarRows(visibleEntries.ToArray()) : Task.CompletedTask;
}
