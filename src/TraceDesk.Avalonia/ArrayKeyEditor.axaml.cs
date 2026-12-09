using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class ArrayKeyEditor : Window
{
    private readonly string left;
    private readonly string right;
    private readonly Func<Dictionary<string, string>, bool> save;
    private readonly Dictionary<string, string> draft;
    private readonly Dictionary<string, string> initialRules;
    private readonly ObservableCollection<ArrayChoice> arrays = [];
    private readonly DispatcherTimer validateTimer;
    private JsonComparison.ArrayKeyAnalysis? analysis;
    private CancellationTokenSource? loading, validation;
    private FieldChoice[] fields = [];
    private bool switching;

    public ArrayKeyEditor() : this("", new("", "", []), null, _ => true) { }

    internal ArrayKeyEditor(string scope, ComparisonArrays data, IReadOnlyDictionary<string, string>? rules,
        Func<Dictionary<string, string>, bool> save)
    {
        left = data.Left;
        right = data.Right;
        var locations = data.Locations;
        this.save = save;
        draft = rules == null ? new(StringComparer.Ordinal) : new(rules, StringComparer.Ordinal);
        initialRules = draft.Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => Normalize(pair.Value), StringComparer.Ordinal);
        InitializeComponent();
        ScopeLabel.Text = scope;
        validateTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(160) };
        validateTimer.Tick += (_, _) => ValidateKey();
        Closed += (_, _) =>
        {
            loading?.Cancel();
            validation?.Cancel();
            validateTimer.Stop();
        };
        foreach (var location in locations) arrays.Add(new(location) { HasRule = draft.ContainsKey(location.Path) });
        foreach (string path in draft.Keys.Where(path => !locations.Any(location => location.Path == path)))
            arrays.Add(new(new(path, null, null)) { HasRule = true });
        Arrays.ItemsSource = arrays;
        Arrays.SelectedItem = arrays.FirstOrDefault(choice => choice.HasRule) ?? arrays.FirstOrDefault();
    }

    private sealed class ArrayChoice(JsonArrayLocation location) : INotifyPropertyChanged
    {
        public string Path => location.Path;
        public string Counts => $"Слева {location.LeftCount?.ToString() ?? "—"} · Справа {location.RightCount?.ToString() ?? "—"}";
        public string RuleMark => HasRule ? "✓" : "";
        private bool hasRule;
        public bool HasRule
        {
            get => hasRule;
            set { hasRule = value; PropertyChanged?.Invoke(this, new(nameof(RuleMark))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class FieldChoice(string name, string coverage) : INotifyPropertyChanged
    {
        public string Name { get; } = name;
        public string Coverage { get; } = coverage;
        private bool chosen;
        public bool Chosen
        {
            get => chosen;
            set
            {
                if (chosen == value) return;
                chosen = value;
                PropertyChanged?.Invoke(this, new(nameof(Chosen)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private async void ArrayChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Arrays.SelectedItem is not ArrayChoice choice) return;
        if (e.RemovedItems.OfType<ArrayChoice>().FirstOrDefault() is { } previous)
            StoreKey(previous);
        loading?.Cancel();
        validation?.Cancel();
        validateTimer.Stop();
        analysis = null;
        PathLabel.Text = choice.Path;
        Suggestions.ItemsSource = null;
        FieldList.ItemsSource = fields = [];
        SuggestionStatus.Text = "Анализ полей…";
        switching = true;
        KeyInput.Text = draft.GetValueOrDefault(choice.Path, "");
        FieldSearch.Text = "";
        switching = false;
        SetValidation();

        using var work = new CancellationTokenSource();
        loading = work;
        try
        {
            var data = await Task.Run(() => new JsonComparison.ArrayKeyAnalysis(left, right, choice.Path, work.Token), work.Token);
            work.Token.ThrowIfCancellationRequested();
            analysis = data;
            fields = data.Fields.Select(name => new FieldChoice(name,
                data.Present(name) == data.Items ? "" : $"{data.Present(name)} из {data.Items}")).ToArray();
            FieldList.ItemsSource = fields;
            Suggestions.ItemsSource = data.Suggestions;
            Suggestions.SelectedIndex = data.Suggestions.Count > 0 ? 0 : -1;
            SuggestionStatus.Text = data.Suggestions.Count > 0
                ? "Варианты проверены на уникальность в сравниваемых массивах."
                : fields.Length == 0 ? "Нет полей элементов для подбора. Можно ввести ключ вручную."
                : "Подходящий ключ не найден автоматически. Отметьте поля вручную.";
            FilterFields(this, null);
            UpdateChecks();
            SetValidation();
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (InvalidOperationException) { SuggestionStatus.Text = "Не удалось прочитать поля массива."; }
        finally { if (loading == work) loading = null; }
    }

    private void FilterFields(object? sender, TextChangedEventArgs? e)
    {
        if (FieldList == null) return;
        string query = FieldSearch.Text?.Trim() ?? "";
        FieldList.ItemsSource = fields.Where(option => option.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private void KeyChanged(object? sender, TextChangedEventArgs e)
    {
        if (switching || Arrays.SelectedItem is not ArrayChoice choice) return;
        StoreKey(choice);
        SaveStatus.Text = "";
        UpdateChecks();
        SetValidation();
    }

    private void StoreKey(ArrayChoice choice)
    {
        draft[choice.Path] = (KeyInput.Text ?? "").Trim();
        choice.HasRule = draft[choice.Path].Length > 0;
        SaveButton.IsEnabled = draft.Any(pair => Normalize(pair.Value) != initialRules.GetValueOrDefault(pair.Key, ""));
    }

    private static string Normalize(string expression) => string.Join(" + ", JsonComparison.KeyFields(expression));

    private void UpdateChecks()
    {
        var selected = JsonComparison.KeyFields(KeyInput.Text ?? "").ToHashSet(StringComparer.Ordinal);
        foreach (var option in fields) option.Chosen = selected.Contains(option.Name);
    }

    private void ToggleField(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: FieldChoice field } checkBox) return;
        var selected = JsonComparison.KeyFields(KeyInput.Text ?? "").Where(value => value.Length > 0 && value != field.Name).ToList();
        if (checkBox.IsChecked == true) selected.Add(field.Name);
        KeyInput.Text = string.Join(" + ", selected);
    }

    private void SuggestionChanged(object? sender, SelectionChangedEventArgs e) => UseSuggestion.IsEnabled = Suggestions.SelectedItem is string;
    private void ApplySuggestion(object? sender, RoutedEventArgs e) { if (Suggestions.SelectedItem is string key) KeyInput.Text = key; }
    private void ClearKey(object? sender, RoutedEventArgs e) => KeyInput.Clear();

    private static bool ValidKey(string[] parts) =>
        parts.All(part => !part.Split('.').Any(string.IsNullOrWhiteSpace)) &&
        parts.Distinct(StringComparer.Ordinal).Count() == parts.Length;

    private void SetValidation()
    {
        validateTimer.Stop();
        validation?.Cancel();
        if (string.IsNullOrWhiteSpace(KeyInput.Text))
            KeyStatus.Text = "Отметьте поля или выберите предложенный ключ.";
        else if (!ValidKey(JsonComparison.KeyFields(KeyInput.Text ?? "")))
            KeyStatus.Text = "Заполните все части ключа и уберите повторяющиеся поля.";
        else if (analysis == null) KeyStatus.Text = "Ожидание анализа полей…";
        else if (analysis.Items == 0) KeyStatus.Text = "В текущих телах нет элементов для проверки.";
        else { KeyStatus.Text = "Проверка ключа…"; validateTimer.Start(); }
    }

    private async void ValidateKey()
    {
        validateTimer.Stop();
        var data = analysis;
        if (data == null) return;
        var parts = JsonComparison.KeyFields(KeyInput.Text ?? "");
        using var work = new CancellationTokenSource();
        validation = work;
        try
        {
            var check = await Task.Run(() => data.Check(parts, work.Token), work.Token);
            work.Token.ThrowIfCancellationRequested();
            KeyStatus.Text = check.Unique
                ? $"Ключ уникален в проверенных массивах. Общих ключей слева и справа: {check.Common}."
                : $"Ключ есть не у всех элементов или повторяется. Без ключа: {check.Missing} · повторы: {check.Duplicates}.";
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        finally { if (validation == work) validation = null; }
    }

    private async void AddPath(object? sender, RoutedEventArgs e)
    {
        var input = new TextBox { Text = "$", Classes = { "input" } };
        var ok = new Button { Content = "Добавить", Classes = { "tool", "primary" }, IsDefault = true };
        var cancel = new Button { Content = "Отмена", Classes = { "tool" }, IsCancel = true };
        var dialog = new Window
        {
            Title = "Путь к массиву", CanResize = false, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(14), Spacing = 8, Width = 380, Children =
                {
                    new TextBlock { Text = "Примеры: $, $.items и $.groups[*].items." }, input,
                    new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { cancel, ok } }
                }
            }
        };
        cancel.Click += (_, _) => dialog.Close(null);
        ok.Click += (_, _) => dialog.Close(input.Text?.Trim());
        string? path = await WindowChrome.ShowDialog<string?>(dialog, this, "JsonBraces");
        if (path == null) return;
        if (path != "$" && !path.StartsWith("$.") && !path.StartsWith("$["))
        {
            SaveStatus.Text = "Путь к массиву должен начинаться с $.";
            return;
        }
        var match = arrays.FirstOrDefault(choice => choice.Path == path);
        if (match == null) arrays.Add(match = new(new(path, null, null)));
        Arrays.SelectedItem = match;
        Arrays.ScrollIntoView(match);
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);

    private void SaveRules(object? sender, RoutedEventArgs e)
    {
        if (Arrays.SelectedItem is ArrayChoice active) StoreKey(active);
        if (!SaveButton.IsEnabled) return;
        var rules = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, expression) in draft)
        {
            if (string.IsNullOrWhiteSpace(expression)) continue;
            var parts = JsonComparison.KeyFields(expression);
            if (!ValidKey(parts))
            {
                Arrays.SelectedItem = arrays.First(choice => choice.Path == path);
                SaveStatus.Text = $"Проверьте поля ключа для {path}.";
                return;
            }
            rules.Add(path, string.Join(" + ", parts));
        }
        if (save(rules)) Close(true);
        else SaveStatus.Text = "Не удалось сохранить ключи массивов.";
    }
}
