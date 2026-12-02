using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using System.Text.Json;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private ExchangeComparison? comparisonPage;
    private Dictionary<string, Dictionary<string, string>>? comparisonArrayKeys;
    internal ComparisonViewOptions ComparisonOptions { get; set; } = new();
    private string ArrayKeysFile => Path.Combine(directory, "comparison-array-keys.json");

    private void CompareJournalKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.D || e.KeyModifiers != KeyModifiers.None || Journal.SelectedItems.Count == 0) return;
        e.Handled = true;
        CompareJournalSelection(fromShortcut: true);
    }

    private void CompareJournalSelection(bool fromShortcut)
    {
        var selected = Journal.SelectedItems.OfType<Exchange>().ToHashSet();
        if (selected.Count == 0) return;
        var page = selected.Count == 1 ? comparisonPage ?? new(this) : new ExchangeComparison(this);
        bool activate = !fromShortcut || selected.Count > 1 || page.CandidateCount > 0;
        var ordered = selected.Count == 1 ? selected : visibleEntries.Where(selected.Contains);
        page.AddEntries(ordered, selectRight: selected.Count == 1 && activate);
        if (page.CandidateCount == 0)
        {
            Feedback.Text = "Выбранные записи больше не доступны.";
            page.Stop();
            return;
        }
        SetComparisonPage(page);
        ShowComparisonWorkspace(activate);
        if (!activate) Feedback.Text = "Запрос добавлен в сравнение. Выберите ещё один запрос и нажмите D.";
    }

    private void ComparePair(Exchange first, Exchange second)
    {
        var page = new ExchangeComparison(this);
        page.AddEntries([first, second]);
        SetComparisonPage(page);
        ShowComparisonWorkspace(true);
    }

    private void SetComparisonPage(ExchangeComparison page)
    {
        if (comparisonPage == page) return;
        comparisonPage?.Stop();
        comparisonPage = page;
        ComparisonWorkspace.Content = page;
        WorkspaceTabs.IsVisible = true;
    }

    private void OpenComparison(object? sender, RoutedEventArgs e)
    {
        if (comparisonPage == null) SetComparisonPage(new(this));
        ShowComparisonWorkspace(true);
    }

    private void ShowJournalWorkspace(object? sender, RoutedEventArgs e) => ShowComparisonWorkspace(false);

    private void ShowComparisonWorkspace(bool active)
    {
        ComparisonWorkspace.IsVisible = active;
        JournalWorkspace.IsVisible = JournalFooter.IsVisible = !active;
        JournalTab.Classes.Set("current", !active);
        ComparisonTab.Classes.Set("current", active);
    }

    private void CloseComparison(object? sender, RoutedEventArgs e)
    {
        ShowComparisonWorkspace(false);
        comparisonPage?.Stop();
        comparisonPage = null;
        ComparisonWorkspace.Content = null;
        WorkspaceTabs.IsVisible = false;
    }

    internal IReadOnlyDictionary<string, string>? GetComparisonArrayKeys(string scope) =>
        ReadArrayKeys().GetValueOrDefault(scope);

    private Dictionary<string, Dictionary<string, string>> ReadArrayKeys()
    {
        if (comparisonArrayKeys != null) return comparisonArrayKeys;
        try
        {
            if (File.Exists(ArrayKeysFile))
                comparisonArrayKeys = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(ArrayKeysFile));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Feedback.Text = ex.Message;
        }
        return comparisonArrayKeys ??= new(StringComparer.Ordinal);
    }

    internal bool SaveComparisonArrayKeys(string scope, Dictionary<string, string> rules)
    {
        var updated = new Dictionary<string, Dictionary<string, string>>(ReadArrayKeys(), StringComparer.Ordinal);
        if (rules.Count == 0) updated.Remove(scope);
        else updated[scope] = rules;
        string temporary = ArrayKeysFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(updated));
            File.Move(temporary, ArrayKeysFile, overwrite: true);
            comparisonArrayKeys = updated;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Feedback.Text = ex.Message;
            return false;
        }
        finally { File.Delete(temporary); }
    }
}
