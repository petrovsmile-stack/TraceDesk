using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    private static readonly string[] ValueTypes = ["String", "Number", "Boolean", "Null", "Object", "Array"];
    private static readonly string[] TargetTitles = ["Поле JSON", "Заголовок", "Host", "Path", "Параметр URL", "Тело целиком", "Поле формы"];
    private static readonly string[] OperationTitles = ["Изменить значение", "Добавить", "Добавить или изменить", "Удалить", "Переименовать",
        "Заменить первое совпадение", "Заменить все совпадения", "По регулярному выражению", "Добавить в массив"];
    private static readonly string[] OperatorTitles = ["равно", "не равно", "больше", "меньше", "не меньше", "не больше",
        "содержит", "по регулярному выражению", "существует", "отсутствует"];
    private static string TargetLabel(BuilderTarget target) => TargetTitles[(int)target];
    private static bool Named(BuilderTarget target) => target is BuilderTarget.Header or BuilderTarget.Form or BuilderTarget.Query or BuilderTarget.Json;
    private static bool Repeated(BuilderTarget target) => target is BuilderTarget.Header or BuilderTarget.Form or BuilderTarget.Query;
    private static bool Replace(BuilderOperation op) => op is BuilderOperation.ReplaceFirst or BuilderOperation.ReplaceAll or BuilderOperation.RegexReplace;
    private static bool Typed(BuilderStep s) => s.Target == BuilderTarget.Json && s.Operation is
        BuilderOperation.Set or BuilderOperation.Add or BuilderOperation.Upsert or BuilderOperation.Append;
    private static bool CanUseValueForm(BuilderStep step) => CanSimplify(step) ||
        step.Operation == BuilderOperation.Set && (step.Target is BuilderTarget.Host or BuilderTarget.Path ||
            Repeated(step.Target) && step.Name.Length != 0);
    private static bool NeedsValue(BuilderStep s) => s.Operation != BuilderOperation.Remove && !(Typed(s) && s.ValueType == "Null");
    private static BuilderTarget[] Targets(bool responseOnly) => responseOnly ?
        [BuilderTarget.Json, BuilderTarget.Header, BuilderTarget.Body, BuilderTarget.Form] : Enum.GetValues<BuilderTarget>();

    private static BuilderOperation[] Operations(BuilderTarget t) => Enum.GetValues<BuilderOperation>().Where(op => t switch
    {
        BuilderTarget.Host => op == BuilderOperation.Set,
        BuilderTarget.Path => op == BuilderOperation.Set || Replace(op),
        BuilderTarget.Body => op is BuilderOperation.Set or BuilderOperation.Remove || Replace(op),
        BuilderTarget.Json => true,
        _ => op != BuilderOperation.Append
    }).ToArray();

    private static ComboBox Select<T>(T[] options, T currentValue, Func<T, string> display, string name, Action<T> change)
    {
        var items = options.Select(display).ToArray();
        int at = Math.Max(0, Array.IndexOf(options, currentValue));
        var box = Choices(items, items[at], name);
        box.HorizontalAlignment = HorizontalAlignment.Stretch;
        box.Bind(ComboBox.BorderBrushProperty, new DynamicResourceExtension("InputLine"));
        ToolTip.SetTip(box, items[at]);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0 && box.SelectedIndex < options.Length)
            {
                ToolTip.SetTip(box, items[box.SelectedIndex]);
                change(options[box.SelectedIndex]);
            }
        };
        return box;
    }

    private TextBox Edit(string value, string name, Action<string> change, bool multiline = false)
    {
        var box = Input(value, name);
        if (multiline)
        {
            box.AcceptsReturn = true;
            box.TextWrapping = global::Avalonia.Media.TextWrapping.Wrap;
            box.MinHeight = 65;
            box.MaxHeight = 164;
        }
        box.TextChanging += (_, _) =>
        {
            change(box.Text ?? "");
            Schedule();
        };
        return box;
    }

    private NumericUpDown Occurrence(int value, Action<int> set)
    {
        var number = new NumericUpDown { Classes = { "builderOccurrence" }, Minimum = 0, Maximum = int.MaxValue, Value = value,
            Increment = 1, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };
        ToolTip.SetTip(number, "0 — все вхождения, 1 — первое, 2 — второе и т. д.");
        AutomationProperties.SetName(number, "Номер вхождения · 0 для всех");
        number.ValueChanged += (_, args) =>
        {
            set((int)(args.NewValue ?? 0));
            Schedule();
        };
        return number;
    }

    private void BuildForm()
    {
        form.Children.Clear();
        actionLabels.Clear();
        scopeChoices = null;
        confirmStep = null;
        editCommands.Children.Clear();
        checkResults.Clear();
        previousField = null;
        AutomationProperties.SetName(editorTitle, "Что изменить");
        var step = current.Active;
        bool adding = current.NewStep != null;
        if (step == null)
        {
            editorTitle.Text = "Новая подмена";
            ToolTip.SetTip(editorTitle, null);
            form.Children.Add(Heading("Что изменить?"));
            form.Children.Add(Note("Нажмите значение в образце или выберите «Добавить»."));
            if (current.Steps.Count > 0) form.Children.Add(Note("Для редактирования выберите подмену в списке ниже."));
            return;
        }

        bool simple = CanUseValueForm(step) && advanced != step;
        bool removingHeader = step is { Target: BuilderTarget.Header, Operation: BuilderOperation.Remove };
        editorTitle.Text = removingHeader ? (IsResponse ? "Удалить заголовок ответа" : "Удалить заголовок запроса") :
            simple ? $"Изменить {DisplayPath(step)}" : adding ? "Новая подмена" : StepTitle(step);
        ToolTip.SetTip(editorTitle, simple && step.Target == BuilderTarget.Json ? step.Name : editorTitle.Text);
        editCommands.Children.Add(changeField);
        var cancel = Button("Отмена", adding ? CancelStep : UndoStep);
        cancel.Classes.Add("command");
        ToolTip.SetTip(cancel, adding ? "Отменить создание подмены" : "Отменить изменения этой подмены");
        if (!adding) AutomationProperties.SetName(cancel, "Отменить изменения");
        editCommands.Children.Add(cancel);
        string confirm = adding ? (removingHeader ? "Добавить подмену" : "Добавить") : "Применить";
        confirmStep = Button(confirm, adding ? ConfirmStep : ApplyStepEdits,
            primary: true, icon: "Check");
        if (adding) AutomationProperties.SetName(confirmStep, "Добавить изменение");
        editCommands.Children.Add(confirmStep);

        if (simple) BuildSimpleChange(step);
        else BuildAdvanced(step);
        var commands = new WrapPanel { ItemSpacing = 5, LineSpacing = 3 };
        if (simple && adding && step.Target == BuilderTarget.Header && !AutomaticHeader(step.Name))
        {
            var remove = Button("Удалить заголовок", () =>
            {
                step.Operation = BuilderOperation.Remove;
                Rebuild(true);
                confirmStep?.Focus();
            }, icon: "Clear");
            remove.Classes.Add("command");
            commands.Children.Add(remove);
        }
        if (!pendingScope.Contains(step))
        {
            var add = BuildConditions(step, simple);
            add.Classes.Add("command");
            add.Bind(global::Avalonia.Controls.Button.ForegroundProperty, new DynamicResourceExtension("Accent"));
            commands.Children.Add(add);
        }
        if (simple && Member(step) is { Index: null } member && sample != null)
        {
            var position = Button("По позиции…", () => PickPosition(step, member));
            position.Classes.Add("command");
            AutomationProperties.SetName(position, "Выбрать по позиции…");
            ToolTip.SetTip(position, "Выбрать по позиции в массиве вместо условий по полям записи");
            commands.Children.Add(position);
        }
        if (CanUseValueForm(step))
        {
            var settings = Button(simple ? "Другие настройки" : "Свернуть настройки", () =>
            {
                advanced = simple ? step : null;
                Rebuild();
            }, icon: "Settings");
            settings.Classes.Add("command");
            if (simple) AutomationProperties.SetName(settings, "Другие настройки…");
            form.Children.Add(Columns("*,Auto", commands, settings));
        }
        else if (commands.Children.Count > 0) form.Children.Add(commands);
    }

    private void BuildAdvanced(BuilderStep step)
    {
        var before = PreviousValue(simple: false);
        var target = Select(Targets(IsResponse), step.Target, TargetLabel, "Объект изменения", t =>
        {
            pendingScope.Remove(step);
            step.Target = t;
            step.Operation = BuilderOperation.Set;
            step.Name = "";
            step.Occurrence = 0;
            step.Filter = null;
            step.ValueType = "String";
            step.Value = "";
            unsetValues.Add(step);
            Rebuild(true);
        });
        var operation = Select(Operations(step.Target), step.Operation,
            op => step.Target == BuilderTarget.Body && op == BuilderOperation.Remove ? "Очистить тело" : OperationTitles[(int)op],
            "Как изменить", op =>
            {
                step.Operation = op;
                if (op == BuilderOperation.Add) step.Occurrence = 0;
                if (!Typed(step)) step.ValueType = "String";
                Rebuild(true);
            });
        var targetField = Field("Что изменить", target);
        var operationField = Field("Как изменить", operation);
        actionLabels.Add(targetField.Children[0]);
        actionLabels.Add(operationField.Children[0]);
        foreach (var label in actionLabels) label.IsVisible = !compactView;
        form.Children.Add(Columns("1*,1.4*", targetField, operationField));

        Grid? pair = null;
        if (Named(step.Target))
        {
            string label = step.Target == BuilderTarget.Json ? "Путь к полю" : "Имя поля";
            var name = Edit(step.Name, label, value => { step.Name = value; pendingScope.Remove(step); });
            if (step.Target == BuilderTarget.Json) name.Watermark = "data.account.balance";
            var browse = IconButton("Search", "Выбрать поле из образца", () => PickTarget(step.Target));
            var property = Field(label, Columns("*,Auto", name, browse));
            if (Typed(step) && step.ValueType is not ("Object" or "Array") && step.Filter == null)
                form.Children.Add(pair = Columns("1*,1.12*", property));
            else form.Children.Add(Repeated(step.Target) && step.Operation != BuilderOperation.Add
                    ? Columns("*,125", property, Field("Вхождение · 0 = все", Occurrence(step.Occurrence, value => step.Occurrence = value)))
                    : property);
            if (step.Target == BuilderTarget.Json) ArrayTools(step, name);
        }
        else AddressNote(step);

        if (Replace(step.Operation))
            form.Children.Add(Field(step.Operation == BuilderOperation.RegexReplace ? "Регулярное выражение" : "Найти",
                Edit(step.Find, "Найти", x => step.Find = x)));
        if (step.Operation != BuilderOperation.Remove)
        {
            string label = step.Operation == BuilderOperation.Rename ? "Новое имя" : "На какое значение";
            var value = Edit(Typed(step) && step.ValueType == "Null" ? "" : step.Value, label, x =>
            {
                step.Value = x;
                if (x.Length == 0) unsetValues.Add(step);
                else unsetValues.Remove(step);
            }, step.Target == BuilderTarget.Body || Typed(step) && step.ValueType is "Array" or "Object");
            if (Typed(step))
            {
                var typedValue = Field(label, TypedInput(value, step.ValueType, "Тип нового значения",
                    x => step.ValueType = x, () => ClearReplacement(step)));
                if (pair != null) Add(pair, typedValue, 0, 1);
                else form.Children.Add(typedValue);
            }
            else form.Children.Add(Field(label, value));
            if (step.ValueType == "String" && step.Operation != BuilderOperation.Rename &&
                step.Target != BuilderTarget.Host && !(step.Target == BuilderTarget.Path && !Replace(step.Operation)))
            {
                var clear = Button("Задать пустую строку", () =>
                {
                    value.Text = "";
                    step.Value = "";
                    unsetValues.Remove(step);
                    value.Watermark = "Пустая строка";
                    Schedule();
                });
                if (step.Value.Length == 0 && !unsetValues.Contains(step)) value.Watermark = "Пустая строка";
                form.Children.Add(Columns("*,Auto", before, clear));
            }
            else form.Children.Add(before);
        }
        else form.Children.Add(before);

        if (pendingScope.Contains(step) && Member(step) is { } member)
        {
            scopeChoices = new StackPanel { Spacing = 5 };
            form.Children.Add(scopeChoices);
            RefreshScope(step, member);
        }
    }

    private void AddressNote(BuilderStep step)
    {
        if (step.Target == BuilderTarget.Host)
            form.Children.Add(Note("Схема и порт сохранятся, Host обновится автоматически. " +
                "Новый сервер получит тело запроса, Cookie и данные авторизации, если вы их не удалите."));
        else if (step.Target == BuilderTarget.Path)
            form.Children.Add(Note("Путь начинается с / и не включает параметры URL."));
    }

    private Button BuildConditions(BuilderStep step, bool simple)
    {
        bool records = Member(step) is { Index: null };
        var mode = Select(Enum.GetValues<BuilderMode>(), step.Mode, m => m switch
        {
            BuilderMode.All => "Все (И)", BuilderMode.Any => "Любое (ИЛИ)", _ => "Всегда"
        }, "При каких условиях", m =>
        {
            step.Mode = m;
            if (m != BuilderMode.Always && step.Conditions.Count == 0)
                step.Conditions.Add(new BuilderCondition { ValueType = step.ValueType });
            Rebuild(true);
        });
        mode.IsVisible = !simple || step.Conditions.Count > 1 || step.Mode == BuilderMode.Always && step.Conditions.Count != 0;
        var scope = step.Mode == BuilderMode.Always ? records ? "Во всех записях" : mode.IsVisible ? "" : "Всегда" :
            records && step.Conditions.Any(c => c.Source == BuilderSource.Item) ? "Для одной и той же записи" : "";
        var heading = Columns("Auto,Auto,*", Heading("Условия"), mode, Line(scope, "Muted"));
        heading.Margin = new Thickness(0, 5, 0, 0);
        form.Children.Add(heading);
        if (step.Mode != BuilderMode.Always)
        {
            form.Children.Add(Columns(ConditionWidths,
                Line(simple ? "Поле" : "Источник", "Muted"), Line("Сравнение", "Muted"),
                Line("Значение", "Muted"), Line("Тип", "Muted"), Line("В образце", "Muted")));
            foreach (var condition in step.Conditions)
                form.Children.Add(ConditionRow(step, condition, false, simple));
        }
        return Button("Добавить условие", async () =>
        {
            if (simple && records && Member(step) is { } member && RecordFields(member) is { Length: > 0 } fields)
            {
                if (await PickField(false, records: fields) is { } field &&
                    !disposed && current.Active == step) ChooseRecord(step, member, field);
            }
            else AddCondition(null);
        }, icon: "Add");
    }

    private static string ReplacementType(BuilderField? field) =>
        field == null || field.ValueType == "Null" ? "String" : field.ValueType;

    private void ClearReplacement(BuilderStep step)
    {
        step.Value = "";
        unsetValues.Add(step);
    }

    private static string TypeLabel(string type) => type switch
    {
        "String" => "Текст", "Number" => "Число", "Boolean" => "Да / нет", "Null" => "null",
        "Object" => "Объект", "Array" => "Массив", _ => type
    };

    private ComboBox TypePicker(TextBox input, string type, string label, Action<string> set, Action clear)
    {
        bool typing = false;
        var picker = Select(ValueTypes, type, TypeLabel, label, next =>
        {
            if (next == "Null" || type == "Null" && !typing) clear();
            set(next);
            if (!typing) Rebuild(true);
        });
        input.Watermark = type switch
        {
            "Null" => "Введите текст вместо null", "Number" => "Число", "Boolean" => "true / false",
            "Array" => "[…]", "Object" => "{…}", _ => "Введите текст"
        };
        if (type == "Null")
        {
            ToolTip.SetTip(input, "Введите текст вместо null или выберите другой тип справа.");
            input.TextChanging += (_, _) =>
            {
                if (typing || string.IsNullOrEmpty(input.Text) || picker.SelectedItem as string != "null") return;
                // Changing the combo without rebuilding keeps focus and the first typed character.
                typing = true;
                picker.SelectedIndex = Array.IndexOf(ValueTypes, "String");
                type = "String";
                typing = false;
                input.Watermark = "Введите текст";
                ToolTip.SetTip(input, null);
                Schedule();
            };
        }
        return picker;
    }

    private Grid TypedInput(TextBox input, string type, string label, Action<string> set, Action clear) =>
        Columns("*,104", input, TypePicker(input, type, label, set, clear));

    private void ArrayTools(BuilderStep step, TextBox name)
    {
        var actions = new WrapPanel { ItemSpacing = 5, LineSpacing = 4 };
        var wildcard = Button("Все элементы [*]", () =>
        {
            if (Member(step) is { Index: not null } member)
            {
                BindRecord(step, member);
                Rebuild(true);
                return;
            }
            var offsets = new Regex(@"\[""(?:\\.|[^""\\])*""\]|\[\d+\]", RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100)).Matches(step.Name).Where(x => x.Value[1] != '"').ToArray();
            if (offsets.Length == 0) step.Name += "[*]";
            else
            {
                var match = offsets.LastOrDefault(x => x.Index <= name.CaretIndex) ?? offsets[^1];
                step.Name = step.Name.Remove(match.Index, match.Length).Insert(match.Index, "[*]");
            }
            Rebuild(true);
        });
        var filter = Button("Отбор по элементу", () =>
        {
            step.Filter = new BuilderCondition { Target = BuilderTarget.Json, Source = BuilderSource.Message };
            Rebuild(true);
        });
        void ShowControls()
        {
            wildcard.IsVisible = step.Name.Contains('[') || step.ValueType == "Array";
            filter.IsVisible = step.Name.Contains("[*]", StringComparison.Ordinal) && step.Filter == null;
            actions.IsVisible = filter.IsVisible || wildcard.IsVisible;
        }
        actions.Children.Add(wildcard);
        actions.Children.Add(filter);
        ShowControls();
        name.TextChanging += (_, _) => ShowControls();
        form.Children.Add(actions);
        if (step.Filter is { } predicate)
        {
            form.Children.Add(Note("Отбор элементов [*] · путь относительно элемента массива"));
            form.Children.Add(ConditionRow(step, predicate, true));
        }
    }

    private void AddCondition(BuilderField? field)
    {
        if (current.Active is not { } step) return;
        if (step.Mode == BuilderMode.Always) step.Mode = BuilderMode.All;
        var condition = new BuilderCondition { ValueType = step.ValueType };
        if (field != null)
        {
            condition.Source = BuilderSource.Message;
            SetConditionField(step, condition, field);
        }
        step.Conditions.Add(condition);
        Rebuild(true);
        Dispatcher.UIThread.Post(() => formScroll.ScrollToEnd(), DispatcherPriority.Loaded);
    }

    private static void UseField(BuilderCondition condition, BuilderField field)
    {
        condition.Target = field.Target;
        condition.Name = field.Name;
        condition.Occurrence = field.Occurrence;
        condition.ValueType = field.ValueType;
        // A sample is context, never a default source of saved body or header values.
        condition.Value = "";
    }

    private Control ConditionRow(BuilderStep step, BuilderCondition condition, bool filter, bool simple = false)
    {
        var panel = new StackPanel { Spacing = 4 };
        var sources = Enum.GetValues<BuilderSource>().Where(s => s switch
        {
            BuilderSource.Request => IsResponse && !filter,
            BuilderSource.Item => !filter && (Member(step) is { Index: null } || condition.Source == s),
            _ => true
        }).ToArray();
        string Source(BuilderSource source) => source switch
        {
            BuilderSource.Current => filter ? "Элемент" : "Текущее поле",
            BuilderSource.Request => RequestLabel,
            BuilderSource.Item => "Поле этой записи",
            _ => filter ? "Поле элемента" : IsResponse ? "Поле ответа" : "Поле запроса"
        };
        void SetSource(BuilderSource x)
        {
            condition.Source = x;
            condition.Target = BuilderTarget.Json;
            condition.Name = "";
            condition.Occurrence = 0;
            condition.ValueType = x == BuilderSource.Current ? step.ValueType : "String";
            Rebuild(true);
        }
        Control source = simple ? ConditionField(step, condition, () => SetSource(BuilderSource.Current)) :
            Select(sources, condition.Source, Source, "Источник условия", SetSource);
        var remove = IconButton("Close", filter ? "Снять отбор" : "Удалить условие", () =>
        {
            if (filter) step.Filter = null;
            else
            {
                step.Conditions.Remove(condition);
                if (step.Conditions.Count == 0) step.Mode = BuilderMode.Always;
            }
            Rebuild(true);
        });

        var op = Select(Enum.GetValues<BuilderOperator>(), condition.Operator, x => OperatorTitles[(int)x], "Проверка", x =>
        {
            condition.Operator = x;
            Rebuild(true);
        });
        var line = ConditionLine(condition, source, op, remove, filter);
        if (simple || !filter && condition.Source == BuilderSource.Current) return line;
        panel.Children.Add(line);
        if (condition.Source != BuilderSource.Current)
        {
            var name = Edit(condition.Name, "Поле условия", x => condition.Name = x);
            name.Watermark = filter ? "currency" : "Путь или имя поля";
            if (filter || condition.Source == BuilderSource.Item) panel.Children.Add(name);
            else
            {
                var kind = Select(Targets(IsResponse && condition.Source != BuilderSource.Request), condition.Target, TargetLabel,
                    "Объект условия", x =>
                    {
                        condition.Target = x;
                        condition.Name = "";
                        condition.Occurrence = 0;
                        condition.ValueType = "String";
                        Rebuild(true);
                    });
                var pick = IconButton("Search", "Выбрать поле условия из образца", async () =>
                {
                    if (await PickField(condition.Source == BuilderSource.Request) is not { } f || disposed || current.Active != step) return;
                    SetConditionField(step, condition, f);
                    Rebuild(true);
                });
                if (Repeated(condition.Target))
                    panel.Children.Add(Columns("1.2*,1.5*,104,Auto", kind, name,
                        Occurrence(condition.Occurrence, x => condition.Occurrence = x), pick));
                else if (Named(condition.Target)) panel.Children.Add(Columns("1*,1.65*,Auto", kind, name, pick));
                else panel.Children.Add(Columns("*,Auto", kind, pick));
            }
        }

        if (!filter) return panel;
        var card = Panel(panel);
        card.Padding = new Thickness(7, 5);
        return card;
    }
}
