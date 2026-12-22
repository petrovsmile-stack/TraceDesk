using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    internal const string FinishDraft = "Добавьте подмену или отмените её создание.";
    private bool returnToEditor;
    // Keep the clicked cell while the draft is incomplete. Its wildcard target has
    // no preview result yet, and filtering the tree can clear its selection.
    private BuilderField? draftSource;

    private void Begin(BuilderField? field, BuilderTarget target = BuilderTarget.Json, BuilderOperation operation = BuilderOperation.Set,
        bool fromTable = false)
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
        returnToEditor = editing;
        current.NewStep = step;
        fullList = false;
        if (Member(step) is { Index: not null } member && CanSimplify(step) &&
            !(fromTable && SuggestRecord(step, member))) pendingScope.Add(step);
        unsetValues.Add(step);
        draftSource = selectedField = field;
        revealTree = field != null;
        editing = true;
        Rebuild();
        if (field != null) ShowPreviousValue(step, field, null, current.PreviewIndex);
        if (field?.Target == BuilderTarget.Header && operation == BuilderOperation.Remove)
            confirmStep?.Focus();
        formScroll.Offset = default;
    }

    private void CancelStep()
    {
        if (current.NewStep is not { } step) return;
        unsetValues.Remove(step);
        pendingScope.Remove(step);
        pinnedRecords.Remove(step);
        draftSource = null;
        current.NewStep = null;
        Changed?.Invoke();
        if (returnToEditor) SelectStep(current.Index);
        else Overview();
    }

    private void ConfirmStep()
    {
        if (current.NewStep is not { } step) return;
        try { ValidateStep(step); }
        catch (ArgumentException ex) { Message(result, ErrorText(ex), "Error"); return; }
        draftSource = null;
        current.NewStep = null;
        RememberList(current);
        current.Steps.Add(step);
        collapsed = false;
        listSearch.Text = "";
        SelectStep(current.Steps.Count - 1, true);
    }

    private void ApplyStepEdits()
    {
        if (current.Active is not { } step) return;
        try { ValidateStep(step); }
        catch (ArgumentException ex) { Message(result, ErrorText(ex), "Error"); return; }
        current.Original = Copy(step);
        LocateStep();
        if (linkedRows.TryGetValue(current.Index, out var row)) row.Focus();
    }

    private void UndoStep()
    {
        if (current.Active is not { } step || current.Original == null) return;
        unsetValues.Remove(step);
        pendingScope.Remove(step);
        pinnedRecords.Remove(step);
        current.Steps[current.Index] = Copy(current.Original);
        selectedField = null;
        RevealActive();
        Rebuild(true);
    }

    private void RememberList(Stage stage)
    {
        int index = stage.Index;
        bool wasEditing = editing;
        var saved = Copy(stage.Steps);
        var missing = stage.Steps.Select(unsetValues.Contains).ToArray();
        var pending = stage.Steps.Select(pendingScope.Contains).ToArray();
        var pins = stage.Steps.Select(s => pinnedRecords.GetValueOrDefault(s)).ToArray();
        undoAction = () =>
        {
            foreach (var step in stage.Steps)
            {
                unsetValues.Remove(step);
                pendingScope.Remove(step);
                pinnedRecords.Remove(step);
            }
            stage.Steps.Clear();
            stage.Steps.AddRange(saved);
            for (int i = 0; i < saved.Count; i++)
            {
                if (missing[i]) unsetValues.Add(saved[i]);
                if (pending[i]) pendingScope.Add(saved[i]);
                if (pins[i] is { } pin) pinnedRecords[saved[i]] = pin;
            }
            current = stage;
            SelectStep(index, true, open: wasEditing);
        };
    }

    private void SelectStep(int index, bool changed = false, bool open = true)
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
        fullList = false;
        search.Text = "";
        RevealActive();
        editing = open;
        formScroll.Offset = default;
        Rebuild(changed, keepUndo: changed);
        ScrollToStep();
    }

    private void RevealActive()
    {
        RevealTreeSelection();
        if (current.Active is { } activeStep)
        {
            RevealGroup(activeStep.Target);
            if (activeStep.Target == BuilderTarget.Json)
                folded.RemoveWhere(path => activeStep.Name.StartsWith(path + ".", StringComparison.Ordinal) ||
                    activeStep.Name.StartsWith(path + "[", StringComparison.Ordinal));
        }
    }

    private async void StepMenu(Stage stage, int index)
    {
        if (current.NewStep != null)
        {
            Message(result, FinishDraft, "Error");
            return;
        }
        var steps = stage.Steps;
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
        RememberList(stage);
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
                pinnedRecords.Remove(step);
                unsetValues.Remove(step);
                pendingScope.Remove(step);
                index = Math.Min(index, steps.Count - 1);
                break;
        }
        current = stage;
        SelectStep(index, true, open: editing || selection == "duplicate");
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

    private static void TraceChanges(Stage stage, IReadOnlyList<BuilderResult> reports)
    {
        stage.Related.Clear();
        stage.Overwritten.Clear();
        for (int i = 0; i < reports.Count; i++)
        {
            var step = i < stage.Steps.Count ? stage.Steps[i] : stage.NewStep!;
            var report = reports[i];
            if (report.Status is not ("Выполнено" or "Без изменений")) continue;
            if (Member(step) is { Index: null } member)
            {
                foreach (int index in report.Positions) Register(member.PathAt(index), 0);
            }
            else if (Repeated(step.Target))
            {
                foreach (int occurrence in report.Positions) Register(step.Name, occurrence);
            }
            else Register(step.Name, 0);

            void Register(string name, int occurrence)
            {
                var address = Address.Of(step.Target, name, occurrence);
                if (!stage.Related.TryGetValue(address, out var previous)) stage.Related.Add(address, previous = []);
                if (report.Status == "Выполнено" && step.Operation is BuilderOperation.Set or BuilderOperation.Upsert or BuilderOperation.Remove)
                {
                    foreach (var earlier in previous)
                    {
                        if (reports[earlier].Status != "Выполнено") continue;
                        if (!stage.Overwritten.TryGetValue(earlier, out var overlaps))
                            stage.Overwritten.Add(earlier, overlaps = []);
                        overlaps.Add(i);
                    }
                }
                previous.Add(i);
            }
        }
    }

    private static string Conflict(Stage stage, int index) =>
        stage.Overwritten.TryGetValue(index, out var by) ? "Перезапись в № " + string.Join(", ", by.Select(n => n + 1)) : "";

    private void BuildCards()
    {
        linkedRows.Clear();
        cards.Children.Clear();
        var stages = editing ? new[] { current } : [request, response];
        int total = stages.Sum(s => s.Steps.Count);
        var query = listSearch.Text?.Trim() ?? "";
        int visible = 0;
        int enabledCount = stages.Sum(s => s.Steps.Count(step => step.Enabled));
        bool compact = editing && !compactView;
        string widths = compact ? "23,1.08*,1.4*,2.9*,0.8*" : "25,1.05*,1.2*,2*,1*";
        var groups = new List<string>();
        foreach (var stage in stages)
        {
            if (stage.Steps.Count == 0) continue;
            var reports = stage == request ? preview?.RequestSteps : preview?.ResponseSteps;
            string side = stage == request ? "Запрос" : "Ответ";
            foreach (var g in stage.Steps.GroupBy(s => (s.Target, Name: Member(s)?.PathAt(null) ?? s.Name)))
                if (g.Count() > 1) groups.Add($"{Member(g.First())?.Field ?? DisplayPath(g.First())} × {g.Count()}");
            var header = Columns(widths, Line("№", "Muted"), Heading(editing ? "Поле" : side + " · поле"),
                Line("Было → Стало", "Muted"), Line("Условия", "Muted"), Line(compact ? "Совпало" : "На образце", "Muted"));
            header.Margin = new Thickness(33, 2, 42, 3);
            bool showHeader = true;
            for (int i = 0; i < stage.Steps.Count; i++)
            {
                int index = i;
                var step = stage.Steps[i];
                var report = reports?.ElementAtOrDefault(index);
                string target = DisplayPath(step);
                string title = $"{index + 1}. {StepTitle(step)}";
                string formula = Formula(step).ReplaceLineEndings(" · ");
                string status = report?.Status ?? (step.Enabled ? "Без проверки" : "Отключено");
                string issue = preview == null ? "" : Conflict(stage, i);
                string feedback = issue.Length != 0 ? issue : report is { Status: "Выполнено", MatchedCount: > 0 }
                    ? compact ? $"✓ {report.MatchedCount}" : $"Совпадений · {report.MatchedCount}" : status;
                string assignment = step.Operation == BuilderOperation.Remove ? "Удалить" :
                    Expected(step.Value, Typed(step) ? step.ValueType : "String");
                if (report is { Before: not null, Status: "Выполнено" })
                {
                    if (report.MatchedCount > 1) assignment = $"→ {assignment}";
                    else if (step.Operation == BuilderOperation.Set && Typed(step))
                        assignment = $"{Short(report.Before, 36)} → {assignment}";
                    else assignment = $"{Short(report.Before, 36)} → {Short(report.After, 64)}";
                }
                if (step.Operation != BuilderOperation.Set && step.Operation != BuilderOperation.Remove)
                    target = OperationTitles[(int)step.Operation] + " · " + target;
                if (Member(step) is { Index: not null } member)
                    formula = (stage == current ? PositionWarning(step, member) : $"Позиция [{member.Index}] · порядок может измениться") +
                        (step.Mode == BuilderMode.Always ? "" : " · " + formula);
                if (query.Length > 0 && !$"{target} {assignment} {formula}".Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                if (showHeader) cards.Children.Add(header);
                showHeader = false;
                visible++;
                var line = Columns(widths, Line((i + 1).ToString(), "Muted"), Heading(target),
                    Line(assignment, "Accent"), Line(formula, Member(step)?.Index != null ? "JsonNumber" : "Ink"),
                    Line(feedback, issue.Length > 0 ? "JsonNumber" : Color(status)));
                var choose = Flat(line, title, () =>
                {
                    if (stage != current)
                    {
                        collection = null;
                        available = prepared = [];
                        current = stage;
                    }
                    SelectStep(index);
                });
                if (stage == current)
                {
                    TrackRow(choose, index);
                    if (editing && current.NewStep == null && current.Index == index)
                    {
                        choose.Bind(BackgroundProperty, new DynamicResourceExtension("Selection"));
                        choose.BorderThickness = new Thickness(3, 0, 0, 0);
                    }
                }
                ToolTip.SetTip(choose, $"{side} · {title}\n{assignment}\n{formula}\n{feedback} {report?.Reason}");
                var enabled = new CheckBox { IsChecked = step.Enabled, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(enabled, $"{side} · включить подмену № {i + 1}");
                enabled.IsCheckedChanged += (_, _) =>
                {
                    RememberList(stage);
                    step.Enabled = enabled.IsChecked == true;
                    if (stage.Index == index) stage.Original = Copy(step);
                    Rebuild(true, keepUndo: true);
                };
                var menu = IconButton("More", $"{side} · меню подмены № {i + 1}", () => StepMenu(stage, index));
                enabled.IsEnabled = choose.IsEnabled = menu.IsEnabled = !Adding;
                cards.Children.Add(Columns("Auto,*,Auto", enabled, choose, menu));
            }
        }
        counts.Text = query.Length > 0 ? $"{visible} из {total}" : enabledCount == total ? $"{total}" : $"Включено {enabledCount} из {total}";
        if (visible == 0 && total > 0) cards.Children.Add(Line("Подмены не найдены", "Muted"));
        repeats.Text = string.Join("   ·   ", groups);
        ToolTip.SetTip(repeats, repeats.Text);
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
        var member = Member(step);
        if (scopeChoices != null && member != null) RefreshScope(step, member);
        var record = member is { Index: null } ? TreeRecordIndex(member.Collection) : null;
        if (record == null && member is { Index: null } && current.NewStep != null &&
            draftSource is { Target: BuilderTarget.Json } source && ScriptBuilder.ArrayMember(source.Name) is { } origin &&
            origin.Collection == member.Collection && origin.Field == member.Field)
            record = origin.Index;
        var field = record is int selected
            ? JsonField(member!.PathAt(selected))
            : available.FirstOrDefault(f => Matches(f, step));
        ShowPreviousValue(step, field, record != null && field == null ? null : report, index);
        bool checkDraft = invalidDraft != null;
        if (checkDraft) DraftFeedback();
        if (checkDraft ? record == null : report == null) return;
        string? mismatch = null;
        for (int i = 0; i < checkResults.Count; i++)
        {
            var check = report?.Checks.ElementAtOrDefault(i);
            var condition = step.Conditions[i];
            if (checkDraft && condition.Source is not (BuilderSource.Current or BuilderSource.Item)) continue;
            var actualType = condition.Source switch
            {
                BuilderSource.Current => field?.ValueType,
                BuilderSource.Item => null,
                _ => (condition.Source == BuilderSource.Request ? prepared : available)
                    .FirstOrDefault(f => f.Target == condition.Target && MatchesName(f, condition.Name) &&
                        (condition.Occurrence == 0 || f.Occurrence == condition.Occurrence))?.ValueType
            };
            if (record is int item && (checkDraft || report?.Status is "Выполнено" or "Пропущено" or "Без изменений") &&
                condition.Source is BuilderSource.Current or BuilderSource.Item)
            {
                var actual = condition.Source == BuilderSource.Current ? field :
                    JsonField((member! with { Field = condition.Name }).PathAt(item));
                actualType = actual?.ValueType;
                if (checkDraft || report?.FirstItemIndex != item)
                {
                    try { check = ScriptBuilder.CheckSample(condition, actual); }
                    catch (Exception ex) when (IsEditableError(ex) || ex is System.Text.RegularExpressions.RegexMatchTimeoutException)
                    {
                        check = new(null, actual?.Value, ErrorText(ex));
                    }
                }
                if (check?.Passed == false)
                {
                    var name = condition.Source == BuilderSource.Current ? DisplayPath(step) : condition.Name;
                    mismatch ??= actual == null ? $"нет поля {name}" :
                        condition.Operator == BuilderOperator.Equal ? $"{name} = {Expected(actual.Value, actual.ValueType)} вместо {Expected(condition.Value, condition.ValueType)}" :
                        $"не выполнено условие {i + 1}";
                }
            }
            string typed = actualType != null && check?.Actual != null ? $" · {TypeLabel(actualType)}" : "";
            var description = check != null ? $"В образце · {Short(check.Actual, 54)}{typed} · {check.Reason}" :
                report is { Reason.Length: > 0 } ? report.Reason : report?.Status ?? "";
            var color = check?.Passed switch { true => "SocketOutgoing", false => "JsonNumber", null => "Muted" };
            ShowConditionResult(i, check?.Passed, check?.Actual, description, color);
        }
        if (checkDraft || report == null) return;
        string output = report.Status;
        if (report.Reason.Length > 0) output += " · " + report.Reason;
        if (report.Status == "Выполнено" && step is { Target: BuilderTarget.Header, Operation: BuilderOperation.Remove })
            output += report.Positions.Count == 1 ? $" · Заголовок {step.Name} удалён" :
                $" · Удалено заголовков {step.Name} — {report.Positions.Count}";
        else if (report.Status == "Выполнено")
            output += report.MatchedCount > 1 ? $" · Изменено записей — {report.ChangedCount} из {report.MatchedCount}" :
                (Member(step) is { Index: null } ? " · 1 запись" : "") + $" · {Short(report.Before)} → {Short(report.After)}";
        bool skipped = record is int selectedIndex && !report.Positions.Contains(selectedIndex) &&
            report.Status is "Выполнено" or "Пропущено" or "Без изменений";
        if (skipped)
        {
            output = $"Подмена №{index + 1} пропускает выбранную запись";
            if (mismatch != null) output += " · " + mismatch;
            output += $" · Совпадений в образце — {report.MatchedCount}";
        }
        else if (report.Status == "Выполнено" && step.Operation == BuilderOperation.Set && Typed(step) &&
            field != null && field.Value == step.Value && field.ValueType != step.ValueType)
            output = $"В выбранном поле меняется только тип · {TypeLabel(field.ValueType)} → {TypeLabel(step.ValueType)}";
        if (step.Target is BuilderTarget.Host or BuilderTarget.Path or BuilderTarget.Query && preview.Request != null)
            output += "\nИтоговый URL · " + preview.Request.Url;
        if (Conflict(current, index) is { Length: > 0 } conflict) output += " · " + conflict;
        if (current.Overwritten.Where(pair => pair.Value.Contains(index)).Select(pair => pair.Key + 1).ToArray() is { Length: > 0 } earlier)
            output += " · Перезаписывает результат № " + string.Join(", ", earlier);
        Message(result, output, Color(skipped ? "Пропущено" : report.Status));
        ToolTip.SetTip(result, output);

        BuilderField? JsonField(string path) => available.FirstOrDefault(f => f.Target == BuilderTarget.Json && f.Name == path);
    }
}
