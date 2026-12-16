using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    private const string ValueWidths = "1.1*,20,1.8*,0.75*";
    private const string ConditionWidths = "1.7*,1.15*,1.24*,1*,1*,29";
    private SelectableTextBlock before = null!;
    private TextBlock beforeCaption = null!;
    private Button copyBefore = null!;
    private BuilderField? previousField;

    private static SelectableTextBlock SelectableValue()
    {
        var text = new SelectableTextBlock
        {
            Focusable = true, Cursor = new Cursor(StandardCursorType.Ibeam),
            VerticalAlignment = VerticalAlignment.Center, MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        text.Bind(SelectableTextBlock.SelectionBrushProperty, new DynamicResourceExtension("Accent"));
        text.Bind(SelectableTextBlock.SelectionForegroundBrushProperty, new DynamicResourceExtension("OnAccent"));
        return text;
    }

    private Grid PreviousValue(bool simple)
    {
        before = SelectableValue();
        before.Text = "—";
        if (simple) before.FontWeight = FontWeight.SemiBold;
        AutomationProperties.SetName(before, "Исходное значение");
        beforeCaption = Line("", "Muted");
        copyBefore = SectionAction("Copy", "Копировать исходное значение", "Копировать исходное значение целиком", () =>
        {
            if (previousField is { } field)
                CopyField(field, bodyText: available.FirstOrDefault(x => x.Target == BuilderTarget.Body)?.Value);
        });
        copyBefore.IsVisible = false;
        var row = simple ? Columns("*,Auto,Auto", before, beforeCaption, copyBefore)
            : Columns("Auto,*,Auto", beforeCaption, before, copyBefore);
        row.HorizontalAlignment = HorizontalAlignment.Left;
        return row;
    }

    private void BuildValueRow(BuilderStep step)
    {
        var value = Edit(Typed(step) && step.ValueType == "Null" ? "" : step.Value, "На какое значение", text =>
        {
            step.Value = text;
            if (text.Length == 0) unsetValues.Add(step);
            else unsetValues.Remove(step);
        });
        value.Bind(TextBox.BorderBrushProperty, new DynamicResourceExtension("Accent"));
        value.MinHeight = 34;
        value.FontWeight = FontWeight.Medium;
        Control type = Typed(step) ? TypePicker(value, step.ValueType, "Тип нового значения",
            x => step.ValueType = x, () => ClearReplacement(step)) : Line("Текст", "Muted");
        type.MinHeight = value.MinHeight;
        var row = Columns(ValueWidths, PreviousValue(simple: true), Line("→", "Muted"), value, type);
        var labels = Columns(ValueWidths, Line(current.PreviewIndex > 0 ? $"До подмены №{current.PreviewIndex + 1}" : "В образце", "Muted"), Line(""),
            Line("Новое значение", "Accent"), Line("Тип", "Muted"));
        form.Children.Add(new StackPanel { Spacing = 3, Children = { labels, row } });
    }

    private void ShowPreviousValue(BuilderStep step, BuilderField? field, BuilderResult? report, int index)
    {
        string? value = field?.Value ?? report?.Before;
        string label = index > 0 ? "Значение перед заменой" : "Исходное значение";
        bool simple = CanUseValueForm(step) && advanced != step;
        bool multiple = !simple && report?.MatchedCount > 1;
        previousField = multiple ? null : field;
        copyBefore.IsVisible = previousField != null;
        beforeCaption.Text = multiple ? $"Подходит записей — {report!.MatchedCount}" : !simple ? label + " ·" :
            field == null || field.ValueType == "Null" ? "" : TypeLabel(field.ValueType);
        beforeCaption.IsVisible = beforeCaption.Text.Length > 0;
        before.IsVisible = !multiple;
        before.Focusable = before.IsHitTestVisible = !string.IsNullOrEmpty(value);
        // Trim only during layout so selecting all retains the actual value, including line breaks.
        before.Text = value switch { null => "—", "" => "Пустая строка", _ => value };
        ToolTip.SetTip(before, value == null ? null : $"{label} · {DisplayPath(step)}\n{Short(value, 512)}");
    }

    private void ClearConditionResults()
    {
        foreach (var (mark, value) in checkResults) mark.Text = value.Text = "";
    }

    private void ShowConditionResult(int index, bool? passed, string? actual, string description, string color)
    {
        var (mark, label) = checkResults[index];
        Message(mark, passed switch { true => "✓", false => "×", null => "" }, color);
        Message(label, actual switch { null => "—", "" => "«»", _ => actual }, color);
        label.Focusable = label.IsHitTestVisible = !string.IsNullOrEmpty(actual);
        AutomationProperties.SetName(label, description);
        ToolTip.SetTip(label, description);
    }

    private Grid ConditionLine(BuilderCondition condition, Control source, ComboBox op, Button remove, bool filter)
    {
        remove.Classes.Add("command");
        Control expected = Line("—", "Muted"), type = Line("—", "Muted");
        if (condition.Operator is not (BuilderOperator.Exists or BuilderOperator.Missing))
        {
            bool typed = condition.Operator is BuilderOperator.Equal or BuilderOperator.NotEqual;
            var input = Edit(typed && condition.ValueType == "Null" ? "" : condition.Value,
                "Значение условия", x => condition.Value = x);
            input.Watermark = "Значение";
            expected = input;
            type = typed ? TypePicker(input, condition.ValueType, "Тип условия",
                x => condition.ValueType = x, () => condition.Value = "") :
                Line(condition.Operator is BuilderOperator.Contains or BuilderOperator.Regex ? "Текст" : "Число", "Muted");
        }
        if (filter) return Columns("1.25*,1.05*,1.25*,90,29", source, op, expected, type, remove);
        var mark = Line("");
        var actual = SelectableValue();
        checkResults.Add((mark, actual));
        return Columns(ConditionWidths, source, op, expected, type, Columns("Auto,*", mark, actual), remove);
    }

    private Button ConditionField(BuilderStep step, BuilderCondition condition, Action useCurrent)
    {
        string title = condition.Source switch
        {
            BuilderSource.Current => DisplayPath(step),
            BuilderSource.Request => "Запрос · " + Property(condition.Target, condition.Name, condition.Occurrence),
            _ => Property(condition.Target, condition.Name, condition.Occurrence)
        };
        bool item = condition.Source == BuilderSource.Item;
        var field = Button(title, null);
        field.HorizontalAlignment = field.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        field.Padding = new Thickness(6, 3);
        field.Background = Brushes.Transparent;
        field.Bind(global::Avalonia.Controls.Button.BorderBrushProperty, new DynamicResourceExtension("InputLine"));
        field.Content = Columns("*,Auto", Line(title), new IconGlyph { Kind = "ChevronDown", Width = 12, Height = 12 });
        AutomationProperties.SetName(field, item ? "Выбрать поле этой записи" : "Выбрать поле условия");
        ToolTip.SetTip(field, condition.Source switch
        {
            BuilderSource.Current => "Текущее поле · " + title,
            BuilderSource.Item => "Поле этой записи · " + title,
            BuilderSource.Request => RequestLabel + " · " + Property(condition.Target, condition.Name, condition.Occurrence),
            _ => (IsResponse ? "Поле ответа · " : "Поле запроса · ") + title
        });
        if (item && Member(step) is { Index: null } && sample != null)
        {
            field.Click += (_, _) => PickRecordCondition(step, condition);
            return field;
        }

        var menu = new MenuFlyout();
        void Option(string name, Action click)
        {
            var choice = new MenuItem { Header = name };
            choice.Click += (_, _) => click();
            menu.Items.Add(choice);
        }
        async void Choose(bool requestField)
        {
            if (await PickField(requestField) is not { } selected || disposed || current.Active != step) return;
            condition.Source = requestField ? BuilderSource.Request : BuilderSource.Message;
            SetConditionField(step, condition, selected);
            Rebuild(true);
        }
        Option("Текущее поле", useCurrent);
        if (sample != null)
        {
            if (Member(step) is { Index: null }) Option("Поле этой записи…", () => PickRecordCondition(step, condition));
            Option(IsResponse ? "Поле ответа…" : "Поле запроса…", () => Choose(false));
            if (IsResponse) Option(RequestLabel + "…", () => Choose(true));
        }
        Option("Указать вручную…", () => { advanced = step; Rebuild(); });
        field.Flyout = menu;
        return field;
    }
}
