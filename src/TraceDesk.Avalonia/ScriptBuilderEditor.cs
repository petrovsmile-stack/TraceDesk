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
    private readonly StackPanel cards = new() { Spacing = 5 };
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
    private bool collapsed;
    private readonly StackPanel editCommands = Row();
    private readonly Button quickAdd;
    private readonly Border editPane;
    private readonly Border sourcePane;
    private readonly int version;
    private bool active, disposed, narrow, drawer;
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
        showActions = Button("Изменения", () => LayoutColumns(narrow, !drawer));
        quickAdd = Button("Ввести вручную", () => Begin(null), icon: "Add");
        AutomationProperties.SetName(quickAdd, "Добавить изменение вручную");
        ToolTip.SetTip(quickAdd, "Добавить изменение вручную");
        toggleRule = Button("Правило", () => ShowRule(!ruleFields.View.IsVisible));
        toggleRule.IsVisible = compactChecks.IsVisible = false;
        var tabs = Columns("Auto,Auto,*,Auto,Auto,Auto", requestTab, responseTab,
            Line("Проверка на образце · без отправки по сети", "Muted"), toggleRule, showActions, quickAdd);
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
        foldList = Button("Свернуть", () => { collapsed = !collapsed; UpdateList(); });
        Add(list, Columns("Auto,*,Auto", Heading("Список изменений"),
            Line("Применяются сверху вниз", "Muted"), foldList), 0);
        Add(list, changeList, 1);
        actions = Pane(list);
        columns.RowDefinitions = new RowDefinitions("*,Auto");
        Add(columns, sourcePane, 0);
        Add(columns, editPane, 0, 1);
        Add(columns, actions, 1, 1);
        SetRowSpan(sourcePane, 2);
        LayoutColumns(false, false);
        SizeChanged += (_, e) =>
        {
            bool small = e.NewSize.Width < 1010 || e.NewSize.Height < 405;
            if (narrow != small) LayoutColumns(small, false);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != global::Avalonia.Input.Key.Escape || !drawer) return;
            LayoutColumns(narrow, false);
            showActions.Focus();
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

    private void LayoutColumns(bool small, bool show)
    {
        bool widthChanged = narrow != small;
        narrow = small;
        drawer = small && show;
        columns.ColumnDefinitions = new ColumnDefinitions(small ? "35*,65*" : "38*,62*");
        SetColumn(actions, small ? 0 : 1);
        SetRow(actions, small ? 0 : 1);
        sourcePane.IsVisible = !drawer;
        showActions.IsVisible = small;
        actions.Margin = small ? default : new Thickness(0, 7, 0, 0);
        if (widthChanged) BuildCards();
        if (widthChanged) FieldCommands();
        UpdateTabs();
    }

    private void UpdateList()
    {
        actions.IsVisible = narrow ? drawer : current.Steps.Count > 0;
        changeList.IsVisible = narrow || !collapsed;
        changeList.MaxHeight = narrow ? double.PositiveInfinity : 132;
        foldList.IsVisible = !narrow;
        foldList.Content = collapsed ? $"Развернуть ({current.Steps.Count})" : "Свернуть";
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
        RevealActive();
        selectedField = null;
        available = prepared = [];
        search.Text = "";
        preview = null;
        LayoutColumns(narrow, false);
        Rebuild();
    }

    private void UpdateTabs()
    {
        requestTab.Content = $"Запрос ({request.Steps.Count})";
        responseTab.Content = $"Ответ ({response.Steps.Count})";
        requestTab.Classes.Set("primary", !IsResponse);
        responseTab.Classes.Set("primary", IsResponse);
        showActions.Content = drawer ? "Образец" : $"Изменения ({current.Steps.Count})";
        quickAdd.IsEnabled = showActions.IsEnabled = current.NewStep == null;
        UpdateList();
    }

    private void Rebuild(bool changed = false)
    {
        preview = null;
        invalidDraft = null;
        UpdateTabs();
        BuildForm();
        BuildCards();
        ShowFields();
        Schedule(changed);
    }

    private void Schedule(bool changed = true)
    {
        if (changed && current.NewStep == null) Revision++;
        if (changed || current.NewStep != null) Changed?.Invoke();
        if (disposed || !active) return;
        computing?.Cancel();
        computing?.Dispose();
        computing = new CancellationTokenSource();
        preview = null;
        invalidDraft = null;
        foreach (var check in checkResults) check.Text = "";
        compactChecks.Children.Clear();
        if (current.Active is { } step)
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
            var reqIndex = request.PreviewIndex;
            var resIndex = response.PreviewIndex;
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
                IReadOnlyList<BuilderField> sent = reply && run.Request != null
                    ? ScriptBuilder.Fields(run.Request, false, shot!.RequestPartial) : [];
                return (run, fields, sent);
            }, token);
            if (token.IsCancellationRequested || disposed) return;
            preview = completed.run;
            available = completed.fields;
            prepared = completed.sent;
            ShowFields();
            BuildCards();
            ShowResult();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !disposed) Message(result, "Не удалось проверить изменения. " + ErrorText(ex), "Error");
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
