using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private readonly Dictionary<long, JournalColorRule?> journalColorMatches = [];
    private readonly ConditionalWeakTable<DataGridRow, Border> journalColorMarkers = new();
    private readonly Dictionary<Color, IBrush> endpointTextBrushes = [];
    private JournalColorMatcher journalColorMatcher = new([]);
    private CancellationTokenSource? journalColorWork;
    private Task? journalColorTask;
    private bool journalColorScheduled;

    private void StartJournalColors()
    {
        var stored = journalConfig.RowColors ?? new();
        journalConfig = journalConfig with
        {
            RowColors = stored with
            {
                Rules = (stored.Rules ?? []).OfType<JournalColorRule>().Select(rule => rule.NormalizeDurationComparisons())
                    .Where(rule => rule.IsValid
                    && JournalColors.Any(color => color.Value.Equals(rule.Color, StringComparison.OrdinalIgnoreCase)))
                    .DistinctBy(rule => rule.Id).ToArray()
            }
        };
        if (Application.Current is App app)
        {
            app.PropertyChanged += OnJournalColorThemeChanged;
            Closed += (_, _) => app.PropertyChanged -= OnJournalColorThemeChanged;
        }
        JournalColorTogglesButton.ToggleRule = ToggleJournalColorRule;
        JournalColorTogglesButton.UpdateCapacity(ClientSize.Width);
        SizeChanged += (_, e) => JournalColorTogglesButton.UpdateCapacity(e.NewSize.Width);
        RebuildJournalColors();
    }

    private void UpdateJournalColorButton()
    {
        var settings = journalConfig.RowColors;
        int count = settings.Enabled ? settings.Rules.Count(rule => rule.Enabled) : 0;
        JournalColorButton.Classes.Set("active", count != 0);
        ToolTip.SetTip(JournalColorButton, (settings.Enabled, count) switch
        {
            (false, _) => "Цвет строк журнала · Автоматическая подсветка на паузе",
            (_, 0) => "Цвет строк журнала",
            _ => $"Цвет строк журнала · Активных правил: {count}"
        });
    }

    private void RebuildJournalColors()
    {
        ClearJournalColors();
        var settings = journalConfig.RowColors;
        journalColorMatcher = new(settings.Enabled ? settings.Rules : []);
        UpdateJournalColorButton();
        JournalColorTogglesButton.Update(settings);
        RefreshJournalColorVisuals();
        ScheduleJournalColorWork();
    }

    private void ClearJournalColors()
    {
        journalColorWork?.Cancel();
        journalColorMatches.Clear();
    }

    private async Task StopJournalColors()
    {
        JournalColorTogglesButton.Dismiss();
        ClearJournalColors();
        if (journalColorTask != null) await journalColorTask;
    }

    private void ForgetJournalColor(long id) => journalColorMatches.Remove(id);

    private bool NeedsJournalColor(Exchange row) =>
        !journalColorMatches.ContainsKey(row.Id) && !TryJournalColor(row.Color, out _);

    private void ScheduleJournalColorWork()
    {
        if (closing || journalColorScheduled || journalColorWork != null || !journalColorMatcher.HasRules) return;
        journalColorScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            journalColorScheduled = false;
            if (closing || !journalColorMatcher.HasRules) return;
            // Only realized rows need a color. Reading every saved body on rule changes can contend with the journal writer.
            var batch = Journal.GetVisualDescendants().OfType<DataGridRow>()
                .Select(container => container.DataContext).OfType<Exchange>()
                .Where(row => NeedsJournalColor(row) && ReferenceEquals(entries.GetValueOrDefault(row.Id), row))
                .DistinctBy(row => row.Id).ToArray();
            if (batch.Length == 0) return;
            var operation = journalColorWork = new();
            journalColorTask = ResolveJournalColors(batch, journalColorMatcher, operation);
        }, DispatcherPriority.Background);
    }

    private async Task ResolveJournalColors(Exchange[] batch, JournalColorMatcher matcher, CancellationTokenSource operation)
    {
        var token = operation.Token;
        bool continueWork = true;
        try
        {
            var matches = await Task.Run(() =>
            {
                var result = new List<(Exchange Row, JournalColorRule? Rule)>(batch.Length);
                foreach (var row in batch)
                {
                    token.ThrowIfCancellationRequested();
                    result.Add((row, matcher.Find(row, token)));
                }
                return result;
            }, token);
            if (token.IsCancellationRequested || closing) return;
            HashSet<long>? changed = null;
            foreach (var (row, rule) in matches)
            {
                if (!ReferenceEquals(entries.GetValueOrDefault(row.Id), row) || !NeedsJournalColor(row)) continue;
                journalColorMatches[row.Id] = rule;
                if (rule != null) (changed ??= []).Add(row.Id);
            }
            if (changed != null) RefreshJournalColorVisuals(changed);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            continueWork = token.IsCancellationRequested;
            if (!closing && !token.IsCancellationRequested) Feedback.Text = $"Цвет строк: {ex.Message}";
        }
        finally
        {
            journalColorWork = null;
            operation.Dispose();
            if (continueWork) ScheduleJournalColorWork();
        }
    }

    private JournalColorRule? AutomaticJournalColor(Exchange row) => journalColorMatches.GetValueOrDefault(row.Id);

    private void OnJournalColorThemeChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != App.CurrentThemeKeyProperty) return;
        endpointTextBrushes.Clear();
        RefreshJournalColorVisuals();
    }

    private void RefreshJournalColorVisuals(HashSet<long>? changed = null)
    {
        foreach (var row in Journal.GetVisualDescendants().OfType<DataGridRow>())
            if (changed is null || row.DataContext is Exchange exchange && changed.Contains(exchange.Id))
                UpdateJournalColorVisual(row);
    }

    private void UpdateJournalColorVisual(DataGridRow visual)
    {
        var row = visual.DataContext as Exchange;
        var rule = row != null ? AutomaticJournalColor(row) : null;
        bool manual = TryJournalColor(row?.Color, out var color);
        bool marked = manual || TryJournalColor(rule?.Color, out color);
        JournalColorMode? mode = marked ? manual ? JournalColorMode.RowAndMarker : rule!.EffectiveMode : null;
        bool showMarker = mode is JournalColorMode.RowAndMarker or JournalColorMode.LeftMarker;
        byte opacity = manual ? (byte)52 : ActualThemeVariant == ThemeVariant.Dark ? (byte)46 : (byte)36;
        var tint = Color.FromArgb(opacity, color.R, color.G, color.B);
        if (mode is JournalColorMode.RowAndMarker or JournalColorMode.RowBackground)
            visual.Background = new SolidColorBrush(tint);
        else visual.ClearValue(DataGridRow.BackgroundProperty);

        visual.Classes.Set("journalColorRowBackground", mode == JournalColorMode.RowBackground);
        visual.SetValue(JournalColorPaint.SelectedBackgroundProperty, mode == JournalColorMode.RowBackground
            ? new SolidColorBrush(JournalColorPaint.Blend(JournalSelectionSurface(), tint)) : null);
        visual.SetValue(JournalColorPaint.CellBackgroundProperty,
            mode == JournalColorMode.CellBackground ? new SolidColorBrush(tint) : null);
        visual.SetValue(JournalColorPaint.CellTextProperty, mode == JournalColorMode.CellText ? EndpointTextBrush(color) : null);

        string? hint = !marked ? null : manual ? "Ручная отметка" : $"Цвет строки: {rule!.Name}";
        ToolTip.SetTip(visual, row is { Comment.Length: > 0 } ? row.Comment : showMarker ? null : hint);
        AutomationProperties.SetHelpText(visual, hint is null ? row?.Comment : hint +
            (row is { Comment.Length: > 0 } ? $". Комментарий: {row.Comment}" : ""));

        if (!showMarker && !journalColorMarkers.TryGetValue(visual, out _)) return;
        var marker = journalColorMarkers.GetValue(visual, container =>
        {
            container.TemplateApplied += (_, _) => UpdateJournalColorVisual(container);
            return new Border
            {
                Name = "JournalColorMarker", Width = 3, Margin = new Thickness(0, 1, 0, 1),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, ZIndex = 100
            };
        });
        if (showMarker && marker.GetVisualParent() is Panel previous && previous.FindAncestorOfType<DataGridRow>() != visual)
            previous.Children.Remove(marker);
        if (showMarker && marker.GetVisualParent() == null && visual.GetVisualDescendants().FirstOrDefault(
                child => child is Control { Name: "BackgroundRectangle" })?.GetVisualParent() is Panel layer)
        {
            if (layer is Grid grid)
            {
                Grid.SetColumnSpan(marker, Math.Max(1, grid.ColumnDefinitions.Count));
                Grid.SetRowSpan(marker, Math.Max(1, grid.RowDefinitions.Count));
            }
            layer.Children.Add(marker);
        }
        marker.IsVisible = showMarker;
        marker.Background = showMarker ? new SolidColorBrush(color) : null;
        ToolTip.SetTip(marker, hint);
    }

    private Color JournalSurface() => JournalResourceColor("Surface",
        ActualThemeVariant == ThemeVariant.Dark ? Colors.Black : Colors.White);

    private Color JournalSelectionSurface() =>
        JournalColorPaint.Blend(JournalSurface(), JournalResourceColor("JournalHighlight", Colors.Transparent));

    private static Color JournalResourceColor(string key, Color fallback) =>
        Application.Current?.Resources.TryGetResource(key, null, out object? value) == true && value is ISolidColorBrush brush
            ? brush.Color : fallback;

    private IBrush EndpointTextBrush(Color color)
    {
        if (!endpointTextBrushes.TryGetValue(color, out var brush))
            endpointTextBrushes[color] = brush = new SolidColorBrush(
                JournalColorPaint.ReadableText(color, JournalSurface(), JournalSelectionSurface()));
        return brush;
    }

    private static bool TryJournalColor(string? value, out Color color)
    {
        color = default;
        return value is { Length: 7 } && Color.TryParse(value, out color);
    }

    private void ApplyManualJournalColor(Exchange row, string color)
    {
        Run(() =>
        {
            session.Annotate(row, row.Pinned, row.Comment, color);
            ForgetJournalColor(row.Id);
            RefreshJournal();
            RefreshJournalColorVisuals([row.Id]);
            if (NeedsJournalColor(row)) ScheduleJournalColorWork();
        });
    }

    private void OpenJournalColorRules(object? sender, RoutedEventArgs e) => _ = EditJournalColorRules();

    private async Task EditJournalColorRules(Exchange? seed = null, Guid? selected = null)
    {
        JournalColorTogglesButton.Dismiss();
        var dialog = new JournalColorRulesWindow(journalConfig.RowColors, JournalColors, seed, selected, SaveJournalColorSettings);
        await WindowChrome.ShowDialog(dialog, this, "Palette");
        if (seed != null || selected != null) Journal.Focus();
        else JournalColorButton.Focus();
    }

    private string? ToggleJournalColorRule(Guid id)
    {
        var settings = journalConfig.RowColors;
        var rules = settings.Rules.ToArray();
        int index = Array.FindIndex(rules, rule => rule.Id == id);
        if (index < 0) return "Правило больше не доступно.";
        rules[index] = rules[index] with { Enabled = !rules[index].Enabled };
        return SaveJournalColorSettings(settings with { Rules = rules }) is null ? null : "Не удалось сохранить изменение.";
    }

    private string? SaveJournalColorSettings(JournalColorSettings settings)
    {
        var updated = journalConfig with { RowColors = settings };
        try { WriteJournalConfiguration(updated); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return $"Не удалось сохранить правила. {ex.Message}";
        }
        journalConfig = updated;
        RebuildJournalColors();
        return null;
    }
}
