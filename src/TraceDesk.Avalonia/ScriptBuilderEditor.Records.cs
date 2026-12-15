using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;
using ArrayField = TraceDesk.Core.ScriptBuilder.ArrayField;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    private BuilderStep? advanced;
    private readonly HashSet<BuilderStep> pendingScope = [];
    private StackPanel? scopeChoices;

    private static ArrayField? Member(BuilderStep step) =>
        step.Target == BuilderTarget.Json ? ScriptBuilder.ArrayMember(step.Name) : null;

    private static string DisplayPath(BuilderStep step) =>
        Member(step) is { Index: null } m ? m.Field : Property(step.Target, step.Name, step.Occurrence);

    private static bool CanSimplify(BuilderStep step) =>
        step.Target == BuilderTarget.Json && step.Operation == BuilderOperation.Set && step.Filter == null &&
        step.Name.Length > 0 && step.ValueType is not ("Object" or "Array") &&
        (!step.Name.Contains('[') || Member(step) != null);

    private void BuildSimpleChange(BuilderStep step)
    {
        var member = Member(step);
        var field = Input(member?.Field ?? step.Name, "Что изменить");
        field.IsReadOnly = true;
        ToolTip.SetTip(field, step.Name);
        var value = Edit(step.ValueType == "Null" ? "" : step.Value, "На какое значение", text =>
        {
            step.Value = text;
            if (text.Length == 0) unsetValues.Add(step);
            else unsetValues.Remove(step);
        });
        var typed = TypedInput(value, step.ValueType, "Тип нового значения", x => step.ValueType = x,
            () => ClearReplacement(step));
        form.Children.Add(Columns("1*,1.35*", Field("Что изменить", field), Field("На какое значение", typed)));
        form.Children.Add(before);
        if (member != null)
        {
            if (member.Collection.Length > 0) form.Children.Add(Note("Список · " + member.Collection));
            if (member.Index != null)
            {
                var heading = Heading(pendingScope.Contains(step) ? "При каких условиях" :
                    $"Выбрана позиция {member.Index + 1} · порядок записей может измениться");
                form.Children.Add(heading);
                scopeChoices = new StackPanel { Spacing = 6 };
                form.Children.Add(scopeChoices);
                RefreshScope(step, member);
            }
        }
    }

    private void RefreshScope(BuilderStep step, ArrayField member)
    {
        if (scopeChoices == null || member.Index == null) return;
        scopeChoices.Children.Clear();
        if (step.Mode != BuilderMode.Always && step.Conditions.FirstOrDefault(c =>
            c.Source == BuilderSource.Message && c.Target == BuilderTarget.Json &&
            ScriptBuilder.ArrayMember(c.Name) is { } m && m.Collection == member.Collection && m.Index == member.Index) is { } existing)
        {
            var key = ScriptBuilder.ArrayMember(existing.Name)!.Field;
            scopeChoices.Children.Add(Button("Искать по " + Short(key, 36) + " вместо позиции", () =>
            {
                BindRecord(step, member);
                Rebuild(true);
            }, primary: true));
            return;
        }
        var fields = RecordFields(member);
        var candidates = fields.Where(f => f.Name != member.Field && f.ValueType is "Number" or "String" &&
            !string.IsNullOrWhiteSpace(f.Value)).ToArray();
        var suggested = candidates.FirstOrDefault(f => f.Name.Equals("id", StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(f => f.Name.EndsWith("Id", StringComparison.Ordinal) ||
                f.Name.EndsWith("ID", StringComparison.Ordinal) || f.Name.EndsWith("_id", StringComparison.OrdinalIgnoreCase));
        var row = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
        if (suggested != null)
            row.Children.Add(Button($"Где {Short(suggested.Name, 28)} = {Short(Expected(suggested.Value, suggested.ValueType), 25)}",
                () => ChooseRecord(step, member, suggested), primary: true));
        var choose = Button(suggested == null ? "Выбрать поле записи…" : "Другое поле…", async () =>
        {
            if (await PickField(false, records: RecordFields(member)) is { } chosen && !disposed && current.Active == step)
                ChooseRecord(step, member, chosen);
        });
        choose.IsEnabled = fields.Length > 0;
        row.Children.Add(choose);
        if (pendingScope.Contains(step))
        {
            row.Children.Add(Button("Все записи", () => { BindRecord(step, member); Rebuild(true); }));
            row.Children.Add(Button("По позиции", () => { pendingScope.Remove(step); Rebuild(true); }));
        }
        scopeChoices.Children.Add(row);
        scopeChoices.Children.Add(Note("По значению поля запись найдётся даже после изменения порядка."));
    }

    private BuilderField[] RecordFields(ArrayField member)
    {
        int? index = member.Index ?? Results?.ElementAtOrDefault(current.PreviewIndex)?.FirstItemIndex;
        var fields = new List<BuilderField>();
        string prefix = member.Collection + (index.HasValue ? $"[{index}]" : "[");
        foreach (var f in available)
        {
            if (f.Target != BuilderTarget.Json || f.ValueType is "Array" or "Object" ||
                !f.Name.StartsWith(prefix, StringComparison.Ordinal) ||
                ScriptBuilder.ArrayMember(f.Name) is not { } m || m.Collection != member.Collection) continue;
            index ??= m.Index;
            if (m.Index == index) fields.Add(f with { Name = m.Field });
        }
        return fields.ToArray();
    }

    private void BindRecord(BuilderStep step, ArrayField member)
    {
        step.Name = member.PathAt(null);
        pendingScope.Remove(step);
        selectedField = null;
        foreach (var condition in step.Conditions)
        {
            if (condition.Source == BuilderSource.Message && condition.Target == BuilderTarget.Json &&
                ScriptBuilder.ArrayMember(condition.Name) is { } other &&
                other.Collection == member.Collection && other.Index == member.Index)
            {
                condition.Name = other.Field;
                condition.Source = BuilderSource.Item;
            }
        }
    }

    private void ChooseRecord(BuilderStep step, ArrayField member, BuilderField relative)
    {
        BindRecord(step, member);
        if (step.Mode == BuilderMode.Always) step.Mode = BuilderMode.All;
        step.Conditions.Add(new BuilderCondition { Source = BuilderSource.Item, Name = relative.Name,
            ValueType = relative.ValueType, Value = relative.Value });
        Rebuild(true);
    }

    private void SetConditionField(BuilderStep step, BuilderCondition condition, BuilderField field)
    {
        if (condition.Source != BuilderSource.Request && field.Target == BuilderTarget.Json &&
            Member(step) is { } target && ScriptBuilder.ArrayMember(field.Name) is { } other &&
            target.Collection == other.Collection && (target.Index == null || target.Index == other.Index))
        {
            BindRecord(step, target);
            condition.Source = BuilderSource.Item;
            UseField(condition, field with { Name = other.Field });
            if (field.ValueType is not ("Array" or "Object")) condition.Value = field.Value;
        }
        else UseField(condition, field);
    }

    private Control RecordCondition(BuilderStep step, BuilderCondition condition, Button remove)
    {
        var field = Button(Short(condition.Name, 32), async () =>
        {
            if (Member(step) is not { } member) return;
            var selected = await PickField(false, records: RecordFields(member));
            if (selected == null || disposed || current.Active != step) return;
            UseField(condition, selected);
            condition.Value = selected.Value;
            Rebuild(true);
        });
        field.HorizontalAlignment = HorizontalAlignment.Stretch;
        field.HorizontalContentAlignment = HorizontalAlignment.Left;
        field.Content = Columns("*,Auto", Line(condition.Name, "TreeKey"), Label("▾"));
        AutomationProperties.SetName(field, "Выбрать поле этой записи");
        ToolTip.SetTip(field, condition.Name);
        var op = Select(Enum.GetValues<BuilderOperator>(), condition.Operator, x => OperatorTitles[(int)x], "Проверка", x =>
        {
            condition.Operator = x;
            Rebuild(true);
        });
        Control row;
        if (condition.Operator is BuilderOperator.Exists or BuilderOperator.Missing)
            row = Columns("*,*,Auto", field, op, remove);
        else
        {
            row = Columns("1.25*,1.05*,1.9*,Auto", field, op, ConditionValue(condition), remove);
        }
        var feedback = Line("");
        checkResults.Add(feedback);
        var panel = Panel(new StackPanel { Spacing = 4, Children = { row, feedback } });
        panel.Padding = new Thickness(7, 5);
        return panel;
    }
}
