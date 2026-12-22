using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    private static Button TreeButton(Control content, string label, Action? clicked = null)
    {
        var button = Flat(content, label, clicked);
        button.Cursor = new Cursor(StandardCursorType.Hand);
        button.MinHeight = 24;
        button.Padding = new Thickness(3, 0);
        return button;
    }

    private Control FieldRow(SourceRow row)
    {
        var item = row.Item;
        if (row.Value is not { } field)
        {
            if (row.Group is not { } group) return Heading(row.Label);
            Button? add = null;
            if (group is BuilderTarget.Header or BuilderTarget.Query or BuilderTarget.Form)
            {
                var hint = "Добавить · " + TargetLabel(group);
                add = SectionAction("Add", hint, hint, () => Begin(null, group, BuilderOperation.Add));
                add.IsEnabled = !row.Draft;
            }
            var title = SectionTitle(row.Label, row.Count, row.Expanded, open =>
            {
                if (open) hiddenGroups.Remove(group);
                else hiddenGroups.Add(group);
                ShowFields();
            }, add);
            return row.Changed == 0 ? title : Columns("Auto,*", title, Line($"Изменено {row.Changed}", "SocketOutgoing"));
        }

        var ids = current.Related.GetValueOrDefault(Address.Of(field));
        string name = FieldLabel(field);
        Grid line;
        if (item?.Container == true)
        {
            string info = item.Changes > 0 ? $"↔ {item.Changes} {FieldCount(item.Changes)}" : "";
            var title = Columns("*,Auto", Heading(row.Label), Line($"({item.Children.Count})", "Muted"));
            title.HorizontalAlignment = HorizontalAlignment.Left;
            var toggle = TreeButton(Columns("Auto,*,Auto", Chevron(row.Expanded), title,
                Line(info, item.Changes == 0 ? "Muted" : "SocketOutgoing")), "Свернуть или раскрыть " + name, () =>
            {
                tree.SelectedItem = row;
                if (row.Expanded) folded.Add(field.Name);
                else
                {
                    folded.Remove(field.Name);
                    if (item.Index.HasValue) expandedRecords.Add(field.Name);
                }
                ShowFields();
            });
            line = Columns("*", toggle);
            ToolTip.SetTip(line, $"{row.Label} · {name}\n{info}");
        }
        else
        {
            var key = Line(row.Label);
            key.Margin = new Thickness(4, 0, 0, 0);
            var value = TreeValue(row, field, ids);
            line = Columns(item?.Changed == true ? "1*,1.65*" : "1.1*,*", key, value);
            if (!row.Draft && !row.Naming && RemoveHeaderButton(item?.Final, compact: true) is { } remove)
                line = Columns("*,Auto", line, remove);
            ToolTip.SetTip(line, $"{name} · {field.ValueType}\n{Short(field.Value, 500)}");
        }
        int depth = field.Target == BuilderTarget.Body ? 0 : Math.Min(field.Depth + 1, 5);
        line.Margin = new Thickness(depth * LevelIndent + (item?.Container == true ? 0 : LevelIndent - 1), 0, 0, 0);
        AutomationProperties.SetName(line, name);
        if (sample != null)
        {
            var menu = FieldMenu(row, field);
            if (item?.Changed == true && item.Final != null)
                Add("Копировать новое значение", () => CopyField(item.Final, bodyText: display?.Body?.Final?.Value));
            if (current.NewStep == null)
                Add("Добавить отдельную подмену", () => Begin(item?.Final ?? field, fromTable: true));
            if (current.Active != null) Add("Добавить в условия", () => AddCondition(ConditionField(field)));
            if (CaptionMember(field) is { } member)
                Add(CaptionFields(member.Collection).Contains(member.Field)
                    ? "Убрать из названия записи" : "Использовать в названии записи", () => ToggleCaption(member));
            line.ContextMenu = menu;

            void Add(string title, Action run)
            {
                var command = new MenuItem { Header = title };
                command.Click += (_, _) => run();
                menu.Items.Add(command);
            }
        }
        return line;
    }

    private static string FieldCount(int count) => count % 100 is >= 11 and <= 14 ? "полей" :
        (count % 10) switch { 1 => "поле", 2 or 3 or 4 => "поля", _ => "полей" };

    private static ScriptBuilder.ArrayField? CaptionMember(BuilderField field) =>
        field.Target == BuilderTarget.Json && field.ValueType is not ("Object" or "Array")
            ? ScriptBuilder.ArrayMember(field.Name) : null;

    private BuilderField ConditionField(BuilderField field) =>
        available.FirstOrDefault(x => SameField(field, x)) ?? field;

    private Button TreeValue(SourceRow row, BuilderField field, List<int>? ids)
    {
        var item = row.Item;
        string name = FieldLabel(field);
        var member = naming ? CaptionMember(field) : null;
        bool named = member != null && CaptionFields(member.Collection).Contains(member.Field);
        bool automatic = AutomaticHeader(field);
        var links = ids?.Where(i => i < current.Steps.Count).ToList() ?? [];
        string label = member == null ? "Значение · " + name :
            (named ? "Убрать из названия записи · " : "Использовать в названии записи · ") + name;
        string tip = member != null ? label : automatic ? "Автоматический заголовок · нажмите для копирования" :
            current.NewStep != null ? "Выбрать поле для подмены или условия" :
            links.Count > 0 ? "Открыть подмену" : "Изменить значение";
        Control content;
        if (member != null)
        {
            content = Columns("*,Auto", Line(CellValue(field), named ? "Accent" : "Ink"),
                new IconGlyph { Kind = named ? "Tag" : "Add", Width = 14, Height = 14 });
        }
        else if (item?.Changed == true)
        {
            string before = item.Original == null ? "новое" : Value(item.Original);
            string after = item.Final == null ? "удалено" : Value(item.Final);
            string number = ids == null ? "" : string.Join(", ", ids
                .Where(i => Results?.ElementAtOrDefault(i)?.Status == "Выполнено").Select(i => "№" + (i + 1)));
            tip += $"\n{name} · {before} → {after} {number}";
            var updated = Line(after, "SocketOutgoing");
            updated.FontWeight = FontWeight.SemiBold;
            var value = Columns("1*,Auto,1.3*", Line(before, "Muted"), Line("→", "Muted"), updated);
            content = number.Length == 0 ? value : Columns("*,Auto", value, Line(Short(number, 8), "Accent"));
        }
        else
        {
            tip += $"\n{name} · {Short(field.Value, 500)}";
            content = Line(CellValue(field), field.ValueType == "Null" ? "Muted" : "Ink");
        }
        var button = TreeButton(content, label);
        ToolTip.SetTip(button, tip);
        if (member != null) button.Click += (_, _) => ToggleCaption(member);
        else if (naming) button.IsEnabled = false;
        else if (automatic) button.Click += (_, _) => CopyField(field);
        else if (current.NewStep != null) button.Click += (_, _) => tree.SelectedItem = row;
        else if (links.Count > 1)
        {
            var flyout = new MenuFlyout();
            foreach (int i in links)
            {
                var open = new MenuItem { Header = $"№ {i + 1} · {Short(Formula(current.Steps[i]))}" };
                open.Click += (_, _) => SelectStep(i);
                flyout.Items.Add(open);
            }
            var extra = new MenuItem { Header = "Добавить отдельную подмену" };
            extra.Click += (_, _) => Begin(item?.Final ?? field, fromTable: true);
            flyout.Items.Add(extra);
            button.Flyout = flyout;
        }
        else button.Click += (_, _) =>
        {
            if (links.Count == 1) SelectStep(links[0]);
            else Begin(item?.Final ?? field, fromTable: true);
        };
        return button;

        static string Value(BuilderField value) => value.Target == BuilderTarget.Json
            ? Expected(value.Value, value.ValueType) : CellValue(value);
    }
}
