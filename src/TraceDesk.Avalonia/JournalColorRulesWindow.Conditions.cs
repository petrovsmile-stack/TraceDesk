using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class JournalColorRulesWindow
{
    private const string MissingName = "Введите название правила.";
    private const string MissingCondition = "Добавьте хотя бы одно условие.";
    private readonly TextBlock missingConditions = ValidationNote("JournalColorMissingConditions", MissingCondition);
    private readonly List<ConditionRow> conditionRows = [];
    private readonly Dictionary<Guid, (Button Choose, TextBlock Mark)> ruleValidation = [];
    private TextBlock? nameError;
    private bool narrowConditions;

    private void AddCondition()
    {
        if (Selected is not { } current) return;
        rules[selectedIndex] = current with
        {
            Conditions = [.. current.Conditions, new(JournalColorField.Method, JournalColorComparison.Equals, "")]
        };
        RenderConditions();
        FocusCondition(conditionRows[^1]);
    }

    private void RemoveCondition(int position)
    {
        if (Selected is not { } current) return;
        rules[selectedIndex] = current with { Conditions = current.Conditions.Where((_, i) => i != position).ToArray() };
        RenderConditions();
        if (conditionRows.Count != 0) FocusCondition(conditionRows[Math.Min(position, conditionRows.Count - 1)]);
        else
        {
            addCondition.Focus(NavigationMethod.Tab);
            addCondition.BringIntoView();
        }
    }

    private static void FocusCondition(ConditionRow row)
    {
        row.Field.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.Post(() =>
        {
            if (row.Field.IsFocused) row.Field.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void RenderConditions()
    {
        conditions.Children.Clear();
        conditionRows.Clear();
        if (Selected is not { } rule) return;
        var fields = Enum.GetValues<JournalColorField>();
        string[] fieldNames = fields.Select(FieldLabel).ToArray();
        for (int position = 0; position < rule.Conditions.Length; position++)
        {
            int index = position;
            var condition = rule.Conditions[index];
            var field = Choices(fieldNames, FieldLabel(condition.Field), $"Поле условия {index + 1}");
            var comparison = Choices([], "", $"Сравнение в условии {index + 1}");
            var value = Input(condition.Value, $"Значение условия {index + 1}");
            var delete = Button("×", () => RemoveCondition(index));
            var row = new ConditionRow(index + 1, field, comparison, value, delete);
            conditionRows.Add(row);

            IReadOnlyList<JournalColorComparison> comparisons = [];
            bool configuring = false;
            void Configure(JournalColorCondition current)
            {
                configuring = true;
                comparisons = JournalColorCondition.Comparisons(current.Field);
                comparison.ItemsSource = comparisons.Select(ComparisonLabel).ToArray();
                comparison.SelectedIndex = Array.IndexOf(comparisons.ToArray(), current.Comparison);
                value.Text = current.Value;
                value.AcceptsReturn = current.ReadsPayload;
                value.TextWrapping = current.ReadsPayload ? TextWrapping.Wrap : TextWrapping.NoWrap;
                value.MaxHeight = current.ReadsPayload ? 84 : double.PositiveInfinity;
                value.Watermark = current.Field switch
                {
                    JournalColorField.Status => "200 или 5xx",
                    JournalColorField.Duration => "мс",
                    JournalColorField.RequestHeaders or JournalColorField.ResponseHeaders => "Имя: значение",
                    _ => null
                };
                row.SetField(current, narrowConditions);
                configuring = false;
            }

            Configure(condition);
            field.SelectionChanged += (_, _) =>
            {
                if (field.SelectedIndex < 0 || Selected is not { } current) return;
                var next = fields[field.SelectedIndex];
                if (next == current.Conditions[index].Field) return;
                var proposed = new JournalColorCondition(next, JournalColorCondition.Comparisons(next)[0], "");
                SetCondition(index, proposed);
                Configure(proposed);
                UpdateSave();
            };
            comparison.SelectionChanged += (_, _) =>
            {
                if (configuring || comparison.SelectedIndex < 0 || Selected is not { } current) return;
                SetCondition(index, current.Conditions[index] with { Comparison = comparisons[comparison.SelectedIndex] });
                UpdateSave();
            };
            value.TextChanging += (_, _) =>
            {
                if (configuring || Selected is not { } current) return;
                var edited = current.Conditions[index];
                string text = value.Text ?? "";
                if (!edited.ReadsPayload) text = text.Trim();
                else if (edited.Field is JournalColorField.RequestHeaders or JournalColorField.ResponseHeaders)
                    text = text.ReplaceLineEndings("\n");
                SetCondition(index, edited with { Value = text });
                UpdateSave();
            };
            conditions.Children.Add(row);
        }
        UpdateSave();
    }

    private void ReflowConditions(double width)
    {
        bool narrow = width < 450;
        if (narrowConditions == narrow) return;
        narrowConditions = narrow;
        foreach (var row in conditionRows) row.Reflow(narrow);
        if (FocusManager?.GetFocusedElement() is Control focus && ruleEditor.IsVisualAncestorOf(focus))
            Dispatcher.UIThread.Post(() => { if (focus.IsFocused) focus.BringIntoView(); }, DispatcherPriority.Loaded);
    }

    private void SetCondition(int position, JournalColorCondition value)
    {
        if (Selected is not { } current || (uint)position >= (uint)current.Conditions.Length) return;
        var next = current.Conditions.ToArray();
        next[position] = value;
        rules[selectedIndex] = current with { Conditions = next };
    }

    private void UpdateValidation()
    {
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (!ruleValidation.TryGetValue(rule.Id, out var item)) continue;
            string? error = RuleError(rule);
            item.Mark.IsVisible = error != null;
            string? status = i == selectedIndex ? "Выбрано" : null;
            if (error != null) status = status == null ? "Есть ошибка" : "Выбрано, есть ошибка";
            AutomationProperties.SetItemStatus(item.Choose, status);
            AutomationProperties.SetHelpText(item.Choose, error);
            string display = rule.Name.Length == 0 ? "Без названия" : rule.Name;
            ToolTip.SetTip(item.Choose, error == null ? display : $"{display}\n{error}");
        }

        if (Selected is not { } selected || nameInput == null || nameError == null) return;
        string? titleError = string.IsNullOrWhiteSpace(selected.Name) ? MissingName : null;
        ShowValidation(nameInput, nameError, titleError);
        missingConditions.IsVisible = selected.Conditions.Length == 0;
        for (int i = 0; i < conditionRows.Count; i++)
            ShowValidation(conditionRows[i].Value, conditionRows[i].Error, ConditionError(selected.Conditions[i]));
    }

    private static string? RuleError(JournalColorRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Name)) return MissingName;
        if (rule.Conditions.Length == 0) return MissingCondition;
        return rule.Conditions.Select(ConditionError).FirstOrDefault(error => error != null);
    }

    private static string? ConditionError(JournalColorCondition condition)
    {
        if (condition.IsValid) return null;
        if (string.IsNullOrWhiteSpace(condition.Value)) return "Введите значение условия.";
        return condition.Field switch
        {
            JournalColorField.Status => "Введите HTTP-код 100–599 или класс 1xx–5xx.",
            JournalColorField.Duration => "Введите целое неотрицательное число миллисекунд.",
            _ => "Выберите допустимое сравнение."
        };
    }

    private static TextBlock ValidationNote(string name, string text = "")
    {
        var note = Note(text);
        note.Name = name;
        note.IsVisible = false;
        note.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Error"));
        AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Polite);
        return note;
    }

    private static void ShowValidation(Control input, TextBlock note, string? error)
    {
        note.Text = error;
        note.IsVisible = error != null;
        AutomationProperties.SetHelpText(input, error);
    }

    private sealed class ConditionRow : Grid
    {
        private readonly StackPanel valueArea;
        private readonly TextBlock bodyHint = Note("Пробелы в тексте учитываются.");
        private readonly Control delete;
        private bool? stacked;
        private bool readsPayload;
        internal ComboBox Field { get; }
        internal TextBox Value { get; }
        internal TextBlock Error { get; }

        internal ConditionRow(int number, ComboBox field, ComboBox comparison, TextBox value, Button delete)
        {
            Field = field;
            Value = value;
            this.delete = delete;
            field.Name = $"JournalColorField{number}";
            comparison.Name = $"JournalColorComparison{number}";
            value.Name = $"JournalColorValue{number}";
            Error = ValidationNote($"JournalColorValueError{number}");
            valueArea = new StackPanel { Spacing = 3, Children = { value, Error, bodyHint } };
            AutomationProperties.SetName(delete, $"Удалить условие {number}");
            ToolTip.SetTip(delete, $"Удалить условие {number}");
            delete.VerticalAlignment = VerticalAlignment.Top;
            field.VerticalAlignment = comparison.VerticalAlignment = VerticalAlignment.Top;
            field.HorizontalAlignment = comparison.HorizontalAlignment = HorizontalAlignment.Stretch;
            ColumnSpacing = 6;
            RowSpacing = 5;
            Add(this, field, 0);
            Add(this, comparison, 0, 1);
            Add(this, valueArea, 0, 2);
            Add(this, delete, 0, 3);
        }

        internal void SetField(JournalColorCondition condition, bool narrow)
        {
            readsPayload = condition.ReadsPayload;
            bodyHint.IsVisible = condition.Field is JournalColorField.RequestBody or JournalColorField.ResponseBody;
            Reflow(narrow);
        }

        internal void Reflow(bool narrow)
        {
            bool stack = narrow && readsPayload;
            if (stacked == stack) return;
            stacked = stack;
            ColumnDefinitions = new(stack ? "*,*,Auto" : "158,115,*,Auto");
            RowDefinitions = new(stack ? "Auto,Auto" : "Auto");
            SetRow(valueArea, stack ? 1 : 0);
            SetColumn(valueArea, stack ? 0 : 2);
            SetColumnSpan(valueArea, stack ? 3 : 1);
            SetColumn(delete, stack ? 2 : 3);
        }
    }
}
