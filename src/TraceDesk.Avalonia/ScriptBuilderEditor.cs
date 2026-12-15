using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor : Grid, IDisposable
{
    private sealed class Stage(List<BuilderStep> steps)
    {
        internal readonly List<BuilderStep> Steps = Copy(steps);
        internal readonly Dictionary<Address, List<int>> Related = [];
        internal readonly Dictionary<int, HashSet<int>> Overwritten = [];
        internal int Index = steps.Count > 0 ? 0 : -1;
        internal BuilderStep? NewStep;
        internal BuilderStep? Original;
        internal BuilderStep? Active => NewStep ?? Steps.ElementAtOrDefault(Index);
        internal int PreviewIndex => NewStep != null ? Steps.Count : Index;
    }

    private readonly Window owner;
    private readonly ToolRuleFields ruleFields;
    private readonly Func<Exchange[]> journal;
    private readonly Action<Exchange> openJournal;
    private readonly Stage request, response;
    private Stage current;
    private bool IsResponse => current == response;
    private readonly Grid columns = new() { ColumnSpacing = 8 };
    private readonly Border actions;
    private readonly StackPanel cards = new() { Spacing = 1 };
    private readonly Grid overview = new() { RowSpacing = 6 };
    private readonly ContentControl sampleContent = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock counts = Line("", "Muted");
    private readonly TextBlock repeats = Line("", "Accent");
    private readonly Button findField;
    private bool editing;
    private readonly StackPanel form = new() { Spacing = 5 };
    private readonly List<Control> actionLabels = [];
    private readonly StackPanel compactChecks = new() { MaxHeight = 38, ClipToBounds = true };
    private readonly Button toggleRule;
    private readonly ScrollViewer formScroll;
    private readonly TextBlock sourceTitle = Heading("");
    private readonly TextBlock editorTitle = Heading("");
    private readonly TextBlock result = Note();
    private TextBlock before = Note();
    private readonly List<TextBlock> checkResults = [];
    private readonly TextBlock sampleText = Line("");
    private readonly Button requestTab, responseTab, showActions, chooseSample, removeSample, openSample;
    private readonly ScrollViewer changeList;
    private readonly Button foldList;
    private readonly Button undo;
    private Action? undoAction;
    private bool collapsed;
    private bool compactView, fullList;
    private readonly StackPanel editCommands = Row();
    private readonly Button quickAdd;
    private readonly Border editPane;
    private readonly Border sourcePane;
    private readonly int version;
    private bool active, disposed, narrow;
    private CancellationTokenSource? computing, loading;
    private Exchange? entry;
    private Snapshot? sample;
    private BuilderPreview? preview;
    private string? invalidDraft;
    private IReadOnlyList<BuilderField> available = [];
    private IReadOnlyList<BuilderField> prepared = [];
    private readonly HashSet<BuilderStep> unsetValues = [];
    internal Control SampleBar { get; }
    internal event Action? Changed;
    internal event Action? SampleChanged;
    internal int Revision { get; private set; }
    internal bool HasSample => sample != null;
    internal Exchange? SampleEntry => entry;
    internal bool Adding => request.NewStep != null || response.NewStep != null;
    private Button? confirmStep;

    internal ScriptBuilderEditor(Window owner, ScriptRule rule, ToolRuleFields fields, Exchange? source,
        Func<Exchange[]> journal, Action<Exchange> openJournal)
    {
        this.owner = owner;
        ruleFields = fields;
        ruleFields.Changed += UpdateSampleText;
        this.journal = journal;
        this.openJournal = openJournal;
        entry = source;
        version = rule.BuilderVersion;
        request = new(rule.RequestSteps);
        response = new(rule.ResponseSteps);
        current = response.Steps.Count > 0 && request.Steps.Count == 0 ? response : request;
        Saved();
        SampleBar = Columns("*,Auto,Auto,Auto", sampleText,
            chooseSample = Button("Выбрать образец…", ChooseSample),
            openSample = Button("В журнал", () => { if (entry != null) openJournal(entry); }),
            removeSample = IconButton("Close", "Убрать образец", () => Load(null)));
        SampleBar.Margin = new Thickness(10, 0, 0, 0);

        RowDefinitions = new RowDefinitions("Auto,*");
        RowSpacing = 5;
        requestTab = Button("Запрос", () => SelectStage(request));
        responseTab = Button("Ответ", () => SelectStage(response));
        showActions = Button("К образцу", Overview);
        findField = Button("Найти поле", () => OpenFields(), icon: "Search");
        quickAdd = Button("Добавить ▾", null, icon: "Add");
        quickAdd.Flyout = AddMenu();
        ToolTip.SetTip(quickAdd, "Добавить заголовок, параметр или другую подмену");
        toggleRule = Button("Правило", () => ShowRule(!ruleFields.View.IsVisible));
        toggleRule.IsVisible = compactChecks.IsVisible = false;
        var tabs = Columns("Auto,Auto,*,Auto,Auto,Auto,Auto", requestTab, responseTab,
            Line("Проверка на образце · без отправки по сети", "Muted"), toggleRule, findField, showActions, quickAdd);
        Add(this, tabs, 0);
        Add(this, columns, 1);
        copyValue = Button("Копировать значение", () => { if (selectedField != null) CopyField(selectedField); });
        AutomationProperties.SetName(copyValue, "Копировать значение");
        ToolTip.SetTip(copyValue, OperatingSystem.IsMacOS() ? "Копировать значение (⌘C)" : "Копировать значение (Ctrl+C)");
        copyValue.IsEnabled = false;
        sourcePane = Pane(BuildSource());

        formScroll = Scroll(form);
        AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Polite);
        result.MaxHeight = 68;
        result.TextTrimming = TextTrimming.CharacterEllipsis;
        var editor = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 6 };
        Add(editor, Columns("*,Auto", editorTitle, editCommands), 0);
        Add(editor, formScroll, 1);
        var outcome = Panel(new StackPanel { Children = { compactChecks, result } });
        outcome.Padding = new Thickness(8, 6);
        Add(editor, outcome, 2);
        editPane = Pane(editor);

        var list = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 4 };
        changeList = Scroll(cards);
        foldList = Button("Свернуть", () =>
        {
            if (compactView) fullList = !fullList;
            else collapsed = !collapsed;
            UpdateList();
        });
        undo = Button("Отменить", () =>
        {
            var restore = undoAction;
            undoAction = null;
            restore?.Invoke();
        }, icon: "Restore");
        ToolTip.SetTip(undo, "Отменить последнее изменение списка");
        Add(list, Columns("Auto,Auto,*,Auto,Auto,Auto", Heading("Подмены"), counts, repeats,
            Line("Применяются сверху вниз", "Muted"), undo, foldList), 0);
        Add(list, changeList, 1);
        actions = Pane(list);
        overview.RowDefinitions = new RowDefinitions("*,*");
        Add(overview, sampleContent, 0);
        Add(overview, actions, 1);
        Add(this, overview, 1);
        Add(columns, sourcePane, 0);
        Add(columns, editPane, 0, 1);
        LayoutColumns(false);
        SizeChanged += (_, e) =>
        {
            bool small = e.NewSize.Width < 980 || e.NewSize.Height < 405;
            bool compact = e.NewSize.Height < 360;
            if (compact != compactView)
            {
                compactView = compact;
                fullList = false;
                UpdateList();
            }
            if (narrow != small) LayoutColumns(small);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != global::Avalonia.Input.Key.Escape || !editing) return;
            if (current.NewStep != null) CancelStep();
            else Overview();
            e.Handled = true;
        };
    }

    internal void ArrangeHeader(bool builder, double height)
    {
        bool compact = builder && height is > 0 and < 490;
        if (toggleRule.IsVisible == compact) return;
        toggleRule.IsVisible = compactChecks.IsVisible = compact;
        form.Spacing = compact ? 3 : 5;
        foreach (var label in actionLabels) label.IsVisible = !compact;
        ShowRule(!compact);
    }

    private void ShowRule(bool show)
    {
        ruleFields.View.IsVisible = show;
        UpdateSampleText();
        toggleRule.Content = show ? "Скрыть правило" : "Правило";
    }

    private static ScrollViewer Scroll(Control child) => new()
    {
        Content = child, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static TextBlock Line(string text, string? color = null)
    {
        var label = Label(text);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        if (color != null) Message(label, text, color);
        return label;
    }

    private static TextBlock Heading(string text)
    {
        var title = Line(text);
        title.FontWeight = FontWeight.SemiBold;
        return title;
    }

    private static Border Pane(Control content)
    {
        var panel = Panel(content, "Surface");
        panel.Padding = new Thickness(8);
        return panel;
    }

    private static Grid Columns(string widths, params Control[] children)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(widths), ColumnSpacing = 5 };
        for (int i = 0; i < children.Length; i++) Add(grid, children[i], 0, i);
        return grid;
    }

    private void LayoutColumns(bool small)
    {
        narrow = small;
        columns.ColumnDefinitions = new ColumnDefinitions(small ? "31*,69*" : "34*,66*");
        UpdateTabs();
        if (editing) FieldCommands();
        else BuildCards();
    }

    private void Overview()
    {
        if (current.NewStep != null) return;
        if (current.Active is { } step) current.Original = Copy(step);
        editing = false;
        selectedField = null;
        advanced = null;
        Rebuild();
        findField.Focus();
    }

    private void OpenFields(BuilderTarget? group = null)
    {
        editing = true;
        if (group.HasValue) hiddenGroups.Remove(group.Value);
        search.Text = "";
        Rebuild();
        search.IsVisible = true;
        search.Focus();
    }

    private void UpdateList()
    {
        int total = request.Steps.Count + response.Steps.Count;
        undo.IsVisible = undoAction != null;
        actions.IsVisible = total > 0 || undo.IsVisible;
        bool focusList = compactView && fullList && total > 0;
        sampleContent.IsVisible = !focusList;
        changeList.IsVisible = total > 0 && (compactView ? focusList : !collapsed);
        foldList.IsVisible = total > 0;
        overview.RowDefinitions[0].Height = focusList ? GridLength.Auto : GridLength.Star;
        overview.RowDefinitions[1].Height = !changeList.IsVisible || total == 0 ? GridLength.Auto : GridLength.Star;
        overview.RowDefinitions[1].MaxHeight = compactView ? double.PositiveInfinity : 60 + 31 * total + 25 * (request.Steps.Count > 0 && response.Steps.Count > 0 ? 2 : 1);
        foldList.Content = focusList ? "К образцу" : changeList.IsVisible ? "Свернуть" : $"Развернуть ({total})";
    }

    internal static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value))!;

    internal void Activate()
    {
        if (active) return;
        active = true;
        RevealActive();
        Load(entry);
    }

    internal void Saved()
    {
        foreach (var stage in new[] { request, response })
            stage.Original = stage.Steps.ElementAtOrDefault(stage.Index) is { } step ? Copy(step) : null;
    }

    internal void Apply(ScriptRule rule)
    {
        if (rule.Format == ScriptRule.BuilderFormat)
        {
            if (request.NewStep != null || response.NewStep != null)
                throw new ArgumentException(FinishDraft);
            if (pendingScope.Any(step => request.Steps.Contains(step) || response.Steps.Contains(step)))
                throw new ArgumentException("Выберите записи для замены.");
            if (unsetValues.Any(step => (request.Steps.Contains(step) || response.Steps.Contains(step)) && NeedsValue(step)))
                throw new ArgumentException("Введите значение или выберите «Задать пустую строку».");
        }
        rule.BuilderVersion = version;
        rule.RequestSteps = Copy(request.Steps);
        rule.ResponseSteps = Copy(response.Steps);
    }

    private void SelectStage(Stage stage)
    {
        if (stage == current) return;
        current = stage;
        fullList = false;
        RevealActive();
        selectedField = null;
        available = prepared = [];
        search.Text = "";
        preview = null;
        editing = current.NewStep != null;
        collection = null;
        Rebuild();
    }

    private void UpdateTabs()
    {
        requestTab.Content = $"Запрос ({request.Steps.Count})";
        responseTab.Content = $"Ответ ({response.Steps.Count})";
        requestTab.Classes.Set("primary", !IsResponse);
        responseTab.Classes.Set("primary", IsResponse);
        columns.IsVisible = showActions.IsVisible = editing;
        overview.IsVisible = !editing;
        findField.IsVisible = !editing && sample != null;
        requestTab.IsEnabled = responseTab.IsEnabled = current.NewStep == null;
        quickAdd.IsEnabled = showActions.IsEnabled = current.NewStep == null;
        UpdateList();
    }

    private void Rebuild(bool changed = false)
    {
        preview = null;
        invalidDraft = null;
        UpdateTabs();
        if (editing)
        {
            sampleContent.Content = null;
            display = null;
            BuildForm();
            ShowFields();
        }
        else
        {
            BuildCards();
            display = null;
            ShowOverview();
        }
        Schedule(changed);
    }

    private void Schedule(bool changed = true)
    {
        if (changed && current.NewStep == null)
        {
            Revision++;
            if (editing) undoAction = null;
        }
        if (changed || current.NewStep != null) Changed?.Invoke();
        if (disposed || !active) return;
        computing?.Cancel();
        computing?.Dispose();
        computing = new CancellationTokenSource();
        preview = null;
        invalidDraft = null;
        foreach (var check in checkResults) check.Text = "";
        compactChecks.Children.Clear();
        if (editing && current.Active is { } step)
        {
            try { ValidateStep(step); }
            catch (ArgumentException ex) { invalidDraft = ex.Message; }
        }
        if (confirmStep != null) confirmStep.IsEnabled = invalidDraft == null;
        if (invalidDraft != null) DraftFeedback();
        else Message(result, sample == null ? "Без проверки · выберите образец из журнала" : "Проверка на образце…");
        _ = Compute(computing.Token);
    }

    private void DraftFeedback()
    {
        bool incomplete = current.NewStep is { } draft && (pendingScope.Contains(draft) || unsetValues.Contains(draft));
        Message(result, invalidDraft ?? "", incomplete ? "Muted" : "Error");
    }

    private void ValidateStep(BuilderStep step)
    {
        if (pendingScope.Contains(step)) throw new ArgumentException("Выберите, как найти нужные записи.");
        if (NeedsValue(step) && unsetValues.Contains(step))
            throw new ArgumentException(step.ValueType == "String" ? "Введите значение или задайте пустую строку в настройках." : "Введите новое значение.");
        ScriptBuilder.Validate(step, IsResponse);
    }

    private async Task Compute(CancellationToken token)
    {
        try
        {
            await Task.Delay(105, token);
            var shot = sample;
            bool view = !editing;
            var reqIndex = view ? 0 : request.PreviewIndex;
            var resIndex = view ? 0 : response.PreviewIndex;
            bool reply = IsResponse;
            var rule = new ScriptRule { Format = ScriptRule.BuilderFormat, RequestSteps = Copy(request.Steps),
                ResponseSteps = Copy(response.Steps), BuilderVersion = version };
            foreach (var stage in new[] { request, response })
            {
                var steps = stage == request ? rule.RequestSteps : rule.ResponseSteps;
                if (stage.NewStep != null && stage == current && invalidDraft == null)
                    steps.Add(Copy(stage.NewStep));
                for (int i = 0; i < stage.Steps.Count; i++)
                {
                    if (pendingScope.Contains(stage.Steps[i]) || unsetValues.Contains(stage.Steps[i]) && NeedsValue(stage.Steps[i]))
                        steps[i].Enabled = false;
                }
            }
            var completed = await Task.Run(() =>
            {
                var run = ScriptBuilder.Preview(rule, shot?.Request, shot?.Response, shot?.RequestPartial ?? false,
                    shot?.ResponsePartial ?? false, reqIndex, resIndex, token);
                var packet = reply ? run.BeforeResponse : run.BeforeRequest;
                IReadOnlyList<BuilderField> fields = packet == null ? [] :
                    ScriptBuilder.Fields(packet, reply, reply ? shot!.ResponsePartial : shot!.RequestPartial);
                IReadOnlyList<BuilderField> sent = !view && reply && run.Request != null
                    ? ScriptBuilder.Fields(run.Request, false, shot!.RequestPartial) : [];
                var final = reply ? run.Response : run.Request;
                var table = view && final != null
                    ? BuildSample(fields, ScriptBuilder.Fields(final, reply, reply ? shot!.ResponsePartial : shot!.RequestPartial), token)
                    : null;
                return (run, fields, sent, table);
            }, token);
            if (token.IsCancellationRequested || disposed) return;
            preview = completed.run;
            TraceChanges(request, preview.RequestSteps);
            TraceChanges(response, preview.ResponseSteps);
            available = completed.fields;
            prepared = completed.sent;
            if (editing)
            {
                ShowFields();
                ShowResult();
            }
            else
            {
                display = completed.table;
                ShowOverview();
                BuildCards();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !disposed)
            {
                var error = "Не удалось проверить изменения. " + ErrorText(ex);
                if (editing) Message(result, error, "Error");
                else sampleContent.Content = Note(error);
            }
        }
    }

    public void Dispose()
    {
        ruleFields.Changed -= UpdateSampleText;
        disposed = true;
        computing?.Cancel();
        computing?.Dispose();
        loading?.Cancel();
        loading?.Dispose();
    }
}
