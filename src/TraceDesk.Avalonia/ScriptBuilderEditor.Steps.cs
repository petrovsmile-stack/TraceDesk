using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    internal const string FinishDraft = "Нажмите «Добавить изменение» или «Отмена».";

    private void Begin(BuilderField? field, BuilderTarget target = BuilderTarget.Json, BuilderOperation operation = BuilderOperation.Set)
    {
        if (current.NewStep != null)
        {
            Message(result, FinishDraft, "Error");
            return;
        }
        var step = new BuilderStep
        {
            Target = field?.Target ?? target, Name = field?.Name ?? "", Occurrence = field?.Occurrence ?? 0,
            Operation = operation, ValueType = ReplacementType(field)
        };
        current.NewStep = step;
        if (Member(step)?.Index != null && CanSimplify(step)) pendingScope.Add(step);
        unsetValues.Add(step);
        selectedField = field;
        LayoutColumns(narrow, false);
        Rebuild();
        formScroll.Offset = default;
    }

    private void CancelStep()
    {
        if (current.NewStep is not { } step) return;
        unsetValues.Remove(step);
        pendingScope.Remove(step);
        current.NewStep = null;
        Changed?.Invoke();
        Rebuild();
        tree.Focus();
    }

    private void ConfirmStep()
    {
        if (current.NewStep is not { } step) return;
        try { ValidateStep(step); }
        catch (ArgumentException ex) { Message(result, ErrorText(ex), "Error"); return; }
        current.NewStep = null;
        current.Steps.Add(step);
        SelectStep(current.Steps.Count - 1, true);
    }

    private void UndoStep()
    {
        if (current.Active is not { } step || current.Original == null) return;
        unsetValues.Remove(step);
        pendingScope.Remove(step);
        current.Steps[current.Index] = Copy(current.Original);
        selectedField = null;
        Rebuild(true);
    }

    private void SelectStep(int index, bool changed = false)
    {
        if (current.NewStep != null)
        {
            Message(result, FinishDraft, "Error");
            return;
        }
        if (current.Index != index || changed)
        {
            current.Index = index;
            current.Original = current.Active is { } step ? Copy(step) : null;
        }
        selectedField = null;
        RevealActive();
        LayoutColumns(narrow, false);
        formScroll.Offset = default;
        Rebuild(changed);
    }

    private void RevealActive()
    {
        if (current.Active is { } activeStep)
        {
            hiddenGroups.Remove(activeStep.Target);
            if (activeStep.Target == BuilderTarget.Json)
                folded.RemoveWhere(path => activeStep.Name.StartsWith(path + ".", StringComparison.Ordinal) ||
                    activeStep.Name.StartsWith(path + "[", StringComparison.Ordinal));
        }
    }

    private async void StepMenu(int index)
    {
        if (current.NewStep != null)
        {
            Message(result, FinishDraft, "Error");
            return;
        }
        var steps = current.Steps;
        var step = steps[index];
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        var dialog = new Window
        {
            Title = $"{index + 1}. {StepTitle(step)}", Width = 330, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel
        };
        void ActionButton(string text, string icon, string value, bool allowed = true)
        {
            var button = Button(text, () => dialog.Close(value), icon: icon);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.IsEnabled = allowed;
            panel.Children.Add(button);
        }
        ActionButton(step.Enabled ? "Отключить" : "Включить", step.Enabled ? "Pause" : "Play", "toggle");
        ActionButton("Дублировать", "Copy", "duplicate");
        ActionButton("Переместить выше", "ArrowUp", "up", index > 0);
        ActionButton("Переместить ниже", "ArrowDown", "down", index + 1 < steps.Count);
        ActionButton("Удалить", "Clear", "remove");
        ActionButton("Отмена", "Close", "cancel");
        var selection = await WindowChrome.ShowDialog<string?>(dialog, owner, "Script");
        if (disposed || selection is null or "cancel") return;
        switch (selection)
        {
            case "toggle": step.Enabled = !step.Enabled; break;
            case "duplicate":
                var duplicate = Copy(step);
                if (unsetValues.Contains(step)) unsetValues.Add(duplicate);
                if (pendingScope.Contains(step)) pendingScope.Add(duplicate);
                steps.Insert(++index, duplicate);
                break;
            case "up" or "down":
                steps.RemoveAt(index);
                index += selection == "up" ? -1 : 1;
                steps.Insert(index, step);
                break;
            case "remove":
                steps.RemoveAt(index);
                unsetValues.Remove(step);
                pendingScope.Remove(step);
                index = Math.Min(index, steps.Count - 1);
                break;
        }
        SelectStep(index, true);
    }

    private static string StepTitle(BuilderStep s)
    {
        if (CanSimplify(s)) return "Изменить " + DisplayPath(s);
        string action = s.Operation switch
        {
            BuilderOperation.Set => "Изменить",
            BuilderOperation.Remove when s.Target == BuilderTarget.Body => "Очистить",
            _ => OperationTitles[(int)s.Operation]
        };
        return $"{action} · {TargetLabel(s.Target)}";
    }

    private static string Property(BuilderTarget target, string name, int occurrence)
    {
        string key = Named(target) ? name : TargetLabel(target);
        return Repeated(target) ? key + (occurrence == 0 ? " [все]" : $" [{occurrence}]") : key;
    }

    private static string Expected(string value, string type) => type switch
    {
        "Null" => "null",
        "String" => $"«{Short(value, 160)}»",
        _ => Short(value, 160)
    };

    private string RequestLabel => sample?.Local == true ? "Подготовленный запрос" : "Отправленный запрос";

    private string ConditionText(BuilderStep step, BuilderCondition c)
    {
        var key = c.Source == BuilderSource.Current ? DisplayPath(step)
            : (c.Source == BuilderSource.Request ? RequestLabel + " · " : "") + Property(c.Target, c.Name, c.Occurrence);
        string value = c.Operator switch
        {
            BuilderOperator.Exists or BuilderOperator.Missing => "",
            BuilderOperator.Equal or BuilderOperator.NotEqual => " " + Expected(c.Value, c.ValueType),
            _ => " " + Short(c.Value, 160)
        };
        string op = c.Source == BuilderSource.Item && c.Operator == BuilderOperator.Equal ? "=" : OperatorTitles[(int)c.Operator];
        return $"{key} {op}{value}";
    }

    private string Formula(BuilderStep step)
    {
        var formula = step.Mode == BuilderMode.Always ? "Всегда" :
            "Если " + string.Join(step.Mode == BuilderMode.All ? " И " : " ИЛИ ", step.Conditions.Select(c => ConditionText(step, c)));
        if (step.Filter != null) return $"Элементы · {ConditionText(step, step.Filter)}\n{formula}";
        if (Member(step) is { Index: null } member)
            return (member.Collection.Length > 0 ? member.Collection + " · " : "") +
                (step.Mode == BuilderMode.Always ? "Все записи" : formula);
        return formula;
    }

    private static string Color(string? status) => status switch
    {
        "Ошибка" => "Error", "Выполнено" => "SocketOutgoing", "Пропущено" => "JsonNumber", _ => "Muted"
    };

    private IReadOnlyList<BuilderResult>? Results => IsResponse ? preview?.ResponseSteps : preview?.RequestSteps;

    private void BuildCards()
    {
        cards.Children.Clear();
        if (current.Steps.Count == 0) cards.Children.Add(Note("Здесь появятся изменения и результаты проверки на образце."));
        for (int i = 0; i < current.Steps.Count; i++)
        {
            int index = i;
            var step = current.Steps[index];
            var report = Results?.ElementAtOrDefault(index);
            var activeStep = step == current.Active;
            string title = $"{index + 1}. {StepTitle(step)}";
            string field = DisplayPath(step);
            string assignment = step.Operation == BuilderOperation.Remove ? field :
                $"{field} ← {Expected(step.Value, Typed(step) ? step.ValueType : "String")}";
            string formula = Formula(step);
            var menu = IconButton("More", $"Меню изменения № {index + 1}", () => StepMenu(index));
            var choose = Button(title, () => SelectStep(index));
            choose.HorizontalAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetName(choose, title);
            string status = report?.Status ?? (step.Enabled ? "Без проверки" : "Отключено");
            string detail = report?.Reason ?? "";
            if (unsetValues.Contains(step) && NeedsValue(step)) { status = "Ошибка"; detail = "Значение не задано"; }
            if (activeStep && invalidDraft != null) { status = "Ошибка"; detail = invalidDraft; }
            if (report is { Status: "Выполнено" })
                detail = report.MatchedCount > 1 ? $"Изменено записей — {report.ChangedCount}" : $"{Short(report.Before, 32)} → {Short(report.After, 32)}";
            string feedback = status + (detail.Length == 0 ? "" : " · " + detail);
            Control content;
            if (narrow)
            {
                choose.HorizontalContentAlignment = HorizontalAlignment.Left;
                choose.Content = Line(title, activeStep ? "SelectionInk" : "Ink");
                ToolTip.SetTip(choose, title);
                var condition = Note(formula);
                condition.MaxLines = 2;
                condition.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(condition, formula);
                Control summary = condition;
                if (formula.Length > 42 || formula.Contains('\n'))
                {
                    Button expand = null!;
                    expand = IconButton("ChevronDown", $"Показать условия изменения № {index + 1}", () =>
                    {
                        bool folded = condition.MaxLines != 0;
                        condition.MaxLines = folded ? 0 : 2;
                        AutomationProperties.SetName(expand, (folded ? "Свернуть" : "Показать") + $" условия изменения № {index + 1}");
                    });
                    summary = Columns("*,Auto", condition, expand);
                }
                var goal = Line(CanSimplify(step) ? "Новое значение · " + Expected(step.Value, step.ValueType) : assignment, "TreeKey");
                ToolTip.SetTip(goal, assignment);
                var note = Note();
                Message(note, feedback, Color(status));
                content = new StackPanel { Spacing = 3, Children =
                    { Columns("*,Auto", choose, menu), goal, summary, note } };
            }
            else
            {
                string target = CanSimplify(step) ? $"{index + 1}. {field}" : title;
                var name = Line(target, activeStep ? "SelectionInk" : "Ink");
                var replacement = Line(CanSimplify(step) ? "→ " + Expected(step.Value, step.ValueType) : assignment, "TreeKey");
                var state = Line(status, Color(status));
                choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                choose.Content = Columns("1.1*,0.85*,1.85*,Auto", name, replacement, Line(formula.ReplaceLineEndings(" · ")), state);
                ToolTip.SetTip(choose, $"{title}\n{assignment}\n{formula}\n{feedback}");
                content = Columns("*,Auto", choose, menu);
            }
            var card = Panel(content, activeStep ? "Selection" : "SurfaceAlt");
            card.Padding = narrow ? new Thickness(6, 5) : new Thickness(4, 3);
            cards.Children.Add(card);
        }
    }

    private void ShowResult()
    {
        var index = current.PreviewIndex;
        if (current.Active is not { } step || preview == null)
        {
            Message(result, sample == null ? "Без проверки · образец не выбран" : "Выберите поле в образце или укажите его вручную.");
            return;
        }
        var report = Results?.ElementAtOrDefault(index);
        if (scopeChoices != null && Member(step) is { } member) RefreshScope(step, member);
        var field = available.FirstOrDefault(f => Matches(f, step));
        string previous = Short(field?.Value ?? report?.Before, 64);
        string valueLabel = index > 0 ? "Значение перед заменой" : "Исходное значение";
        before.Text = report?.MatchedCount > 1 ? $"Подходит записей — {report.MatchedCount}" :
            $"{valueLabel} · {previous}";
        ToolTip.SetTip(before, field?.Value is { } value ? Short(value, 512) : null);
        if (invalidDraft != null) { DraftFeedback(); return; }
        if (report == null) return;
        for (int i = 0; i < checkResults.Count; i++)
        {
            var check = report.Checks.ElementAtOrDefault(i);
            var condition = step.Conditions[i];
            var actualType = condition.Source switch
            {
                BuilderSource.Current => field?.ValueType,
                BuilderSource.Item => null,
                _ => (condition.Source == BuilderSource.Request ? prepared : available)
                    .FirstOrDefault(f => f.Target == condition.Target && MatchesName(f, condition.Name) &&
                        (condition.Occurrence == 0 || f.Occurrence == condition.Occurrence))?.ValueType
            };
            string typed = actualType != null && check?.Actual != null ? $" · {TypeLabel(actualType)}" : "";
            var description = check == null ? report.Reason.Length == 0 ? report.Status : report.Reason :
                $"В образце · {Short(check.Actual, 54)}{typed} · {check.Reason}";
            var color = check?.Passed switch { true => "SocketOutgoing", false => "JsonNumber", null => "Muted" };
            Message(checkResults[i], description, color);
            ToolTip.SetTip(checkResults[i], description);
            if (i < 2)
            {
                string join = i == 0 ? "Если" : step.Mode == BuilderMode.All ? "И" : "ИЛИ";
                var checkLine = Line($"{join} {ConditionText(step, condition)}");
                ToolTip.SetTip(checkLine, checkLine.Text + "\n" + description);
                var state = Line(check == null ? "Без проверки" : $"{Short(check.Actual, 14)} · {check.Reason}", color);
                compactChecks.Children.Add(Columns("1.8*,*", checkLine, state));
            }
        }
        string output = report.Status;
        if (report.Reason.Length > 0) output += " · " + report.Reason;
        if (report.Status == "Выполнено")
            output += report.MatchedCount > 1 ? $" · Изменено записей — {report.ChangedCount} из {report.MatchedCount}" :
                (Member(step) is { Index: null } ? " · 1 запись" : "") + $" · {Short(report.Before)} → {Short(report.After)}";
        if (step.Target is BuilderTarget.Host or BuilderTarget.Path or BuilderTarget.Query && preview.Request != null)
            output += "\nИтоговый URL · " + preview.Request.Url;
        Message(result, output, Color(report.Status));
        ToolTip.SetTip(result, output);
    }
}
