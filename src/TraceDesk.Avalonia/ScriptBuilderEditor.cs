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
        internal readonly HashSet<BuilderTarget> CollapsedSections = [BuilderTarget.Header];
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
    private readonly Grid columns = new() { ColumnSpacing = 8, RowSpacing = 7, RowDefinitions = new RowDefinitions("*,Auto") };
    private readonly Border actions;
    private readonly StackPanel cards = new() { Spacing = 1 };
    private readonly ContentControl sampleContent = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock counts = Line("", "Muted");
    private readonly TextBlock repeats = Line("", "Accent");
    private readonly TextBlock orderHint = Line("Применяются сверху вниз", "Muted");
    private readonly TextBox listSearch = Input("", "Поиск подмен");
    private readonly Button expandList;
    private readonly Button currentNumber;
    private readonly Button findField;
    private bool editing;
    private readonly StackPanel form = new() { Spacing = 5 };
    private readonly List<Control> actionLabels = [];
    private readonly ScrollViewer formScroll;
    private readonly TextBlock sourceTitle = Heading("");
    private readonly TextBlock editorTitle = Heading("");
    private readonly TextBlock result = Note();
    private readonly List<(TextBlock Mark, SelectableTextBlock Value)> checkResults = [];
    private readonly TextBlock sampleText = Line("");
    private readonly Button requestTab, responseTab, showActions, chooseSample, removeSample, openSample;
    private readonly ScrollViewer changeList;
    private readonly Button foldList;
    private readonly Button undo;
    private Action? undoAction;
    private bool collapsed;
    private bool compactView, fullList;
    private readonly StackPanel editCommands = Row();
    private readonly Button changeField;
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
        editing = current.Steps.Count > 0;
        (chooseSample, openSample, removeSample) = BuildSampleButtons();

        RowDefinitions = new RowDefinitions("Auto,*");
        RowSpacing = 5;
        requestTab = Button("Запрос", () => SelectStage(request));
        responseTab = Button("Ответ", () => SelectStage(response));
        showActions = Button("К образцу", Overview);
        findField = Button("Найти поле", OpenFields, icon: "Search");
        changeField = Button("Сменить поле…", () => PickTarget());
        ToolTip.SetTip(changeField, "Выбрать другое поле для этой подмены из образца");
        quickAdd = Button("Добавить ▾", null, icon: "Add");
        quickAdd.Flyout = AddMenu();
        ToolTip.SetTip(quickAdd, "Добавить заголовок, параметр или другую подмену");
        Add(this, BuildHeaderTabs(), 0);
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
        currentNumber = Button("", LocateStep);
        AutomationProperties.SetName(currentNumber, "Показать выбранную подмену в списке");
        ToolTip.SetTip(currentNumber, "Показать выбранную подмену в списке");
        Add(editor, Columns("Auto,*,Auto", currentNumber, editorTitle, editCommands), 0);
        Add(editor, formScroll, 1);
        var outcome = Panel(result);
        outcome.Padding = new Thickness(8, 6);
        Add(editor, outcome, 2);
        editPane = Pane(editor);

        var list = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 4 };
        changeList = Scroll(cards);
        expandList = IconButton("Maximize", "Развернуть список подмен", () =>
        {
            fullList = !fullList;
            collapsed = false;
            UpdateList();
            BuildCards();
            ScrollToStep();
        });
        foldList = IconButton("ChevronDown", "Свернуть", () =>
        {
            if (compactView) fullList = !fullList;
            else collapsed = !collapsed;
            UpdateList();
            BuildCards();
            ScrollToStep();
        });
        undo = IconButton("Restore", "Отменить", () =>
        {
            var restore = undoAction;
            undoAction = null;
            restore?.Invoke();
        });
        ToolTip.SetTip(undo, "Отменить последнее изменение списка");
        listSearch.Watermark = "Поиск подмен";
        listSearch.Width = 155;
        listSearch.TextChanging += (_, _) =>
        {
            BuildCards();
            changeList.Offset = default;
        };
        Add(list, Columns("Auto,Auto,*,Auto,Auto,Auto,Auto,Auto", Heading("Подмены"), counts, repeats,
            orderHint, listSearch, undo, expandList, foldList), 0);
        Add(list, changeList, 1);
        actions = Pane(list);
        Add(columns, sampleContent, 0);
        Grid.SetColumnSpan(sampleContent, 2);
        Add(columns, actions, 1);
        Add(columns, sourcePane, 0);
        Grid.SetRowSpan(sourcePane, 2);
        Add(columns, editPane, 0, 1);
        LayoutColumns(false);
        SizeChanged += (_, e) =>
        {
            bool small = e.NewSize.Width < 980 || e.NewSize.Height < 405;
            bool compact = e.NewSize.Height < 375;
            if (compact != compactView)
            {
                compactView = compact;
                fullList = false;
                foreach (var label in actionLabels) label.IsVisible = !compact;
                BuildCards();
            }
            if (narrow != small) LayoutColumns(small);
            UpdateList();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != global::Avalonia.Input.Key.Escape || !editing) return;
            if (fullList) { fullList = false; UpdateList(); BuildCards(); }
            else if (current.NewStep != null) CancelStep();
            else Overview();
            e.Handled = true;
        };
    }

    internal void ArrangeHeader(bool builder, double height)
    {
        form.Spacing = builder && height is > 0 and < 490 ? 3 : 5;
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
        columns.ColumnDefinitions = new ColumnDefinitions(small ? "33*,67*" : "34*,66*");
        UpdateTabs();
        if (editing) FieldCommands();
        BuildCards();
    }

    private void Overview()
    {
        if (current.NewStep != null) return;
        if (current.Active is { } step) current.Original = Copy(step);
        editing = false;
        fullList = false;
        listSearch.Text = "";
        selectedField = null;
        advanced = null;
        Rebuild();
        findField.Focus();
    }

    private void OpenFields()
    {
        editing = true;
        fullList = false;
        search.Text = "";
        Rebuild();
        if (current.Active == null) tree.ScrollIntoView(0);
        search.IsVisible = true;
        search.Focus();
    }

    private void UpdateList()
    {
        int total = editing ? current.Steps.Count : request.Steps.Count + response.Steps.Count;
        undo.IsVisible = undoAction != null && !Adding;
        actions.IsVisible = total > 0 || undo.IsVisible;
        bool focusList = fullList && total > 0;
        bool split = editing && !(focusList && compactView);
        sourcePane.IsVisible = split;
        editPane.IsVisible = editing && !focusList;
        sampleContent.IsVisible = !editing && !focusList;
        Grid.SetColumn(actions, split ? 1 : 0);
        Grid.SetColumnSpan(actions, split ? 1 : 2);
        changeList.IsVisible = total > 0 && (compactView ? focusList : !collapsed);
        foldList.IsVisible = total > 0 && (!focusList || compactView);
        expandList.IsVisible = !compactView && changeList.IsVisible;
        listSearch.IsVisible = changeList.IsVisible;
        listSearch.Width = narrow ? 124 : 155;
        orderHint.IsVisible = !editing || Bounds.Width >= 1070 && undoAction == null;
        repeats.IsVisible = !editing;
        currentNumber.IsVisible = editing && current.NewStep == null && current.Index >= 0;
        currentNumber.Content = $"№{current.Index + 1}";
        columns.RowSpacing = actions.IsVisible && !focusList ? 7 : 0;
        columns.RowDefinitions[0].Height = focusList ? GridLength.Auto : GridLength.Star;
        var listRow = columns.RowDefinitions[1];
        listRow.Height = focusList ? GridLength.Star : changeList.IsVisible && editing
            ? new GridLength(Math.Clamp((Bounds.Height - 36) * 0.41, 136, 218)) : GridLength.Auto;
        listRow.MaxHeight = !editing && !focusList && changeList.IsVisible
            ? Math.Clamp((Bounds.Height - 36) * 0.52, 136, 250) : double.PositiveInfinity;
        string title = focusList ? "К редактору" : changeList.IsVisible ? "Свернуть" : $"Развернуть ({total})";
        foldList.Content = !compactView && changeList.IsVisible
            ? new IconGlyph { Kind = "ChevronDown", Width = 14, Height = 14 } : title;
        foldList.Classes.Set("iconOnly", !compactView && changeList.IsVisible);
        AutomationProperties.SetName(foldList, title);
        ToolTip.SetTip(foldList, title);
        ((IconGlyph)expandList.Content!).Kind = focusList ? "RestoreSize" : "Maximize";
        string expandLabel = focusList ? "К редактору" : "Развернуть список подмен";
        AutomationProperties.SetName(expandList, expandLabel);
        ToolTip.SetTip(expandList, expandLabel);
    }

    private void LocateStep()
    {
        listSearch.Text = "";
        collapsed = false;
        fullList = compactView;
        UpdateList();
        BuildCards();
        ScrollToStep();
    }

    private void ScrollToStep()
    {
        if (editing && changeList.IsVisible && linkedRows.TryGetValue(current.Index, out var row))
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => row.BringIntoView(), global::Avalonia.Threading.DispatcherPriority.Loaded);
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
        selectedField = null;
        display = null;
        listSearch.Text = "";
        available = prepared = [];
        search.Text = "";
        preview = null;
        editing = current.Active != null;
        RevealActive();
        collection = null;
        Rebuild();
    }

    private void UpdateTabs()
    {
        requestTab.Content = $"Запрос ({request.Steps.Count})";
        responseTab.Content = $"Ответ ({response.Steps.Count})";
        requestTab.Classes.Set("primary", !IsResponse);
        responseTab.Classes.Set("primary", IsResponse);
        showActions.IsVisible = editing;
        findField.IsVisible = !editing && sample != null;
        requestTab.IsEnabled = responseTab.IsEnabled = current.NewStep == null;
        quickAdd.IsEnabled = showActions.IsEnabled = current.NewStep == null;
        UpdateList();
    }

    private void Rebuild(bool changed = false, bool keepUndo = false)
    {
        preview = null;
        invalidDraft = null;
        UpdateTabs();
        BuildCards();
        if (editing)
        {
            sampleContent.Content = null;
            BuildForm();
            ShowFields();
        }
        else
        {
            display = null;
            ShowOverview();
        }
        Schedule(changed, keepUndo);
    }

    private void Schedule(bool changed = true, bool keepUndo = false)
    {
        if (changed && current.NewStep == null)
        {
            Revision++;
            if (editing && !keepUndo && undoAction != null)
            {
                undoAction = null;
                UpdateList();
            }
        }
        if (changed || current.NewStep != null) Changed?.Invoke();
        if (disposed || !active) return;
        computing?.Cancel();
        computing?.Dispose();
        computing = new CancellationTokenSource();
        preview = null;
        invalidDraft = null;
        ClearConditionResults();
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
                var original = reply ? shot?.Response : shot?.Request;
                bool partial = (reply ? shot?.ResponsePartial : shot?.RequestPartial) == true;
                IReadOnlyList<BuilderField> originalFields = original == null ? [] :
                    (reply ? resIndex : reqIndex) <= 0 ? fields : ScriptBuilder.Fields(original, reply, partial);
                IReadOnlyList<BuilderField> finalFields = final == null ? [] : ScriptBuilder.Fields(final, reply, partial);
                var table = final == null ? null : BuildSample(originalFields, finalFields, token);
                var treeFields = view ? null : BuildTreeFields(originalFields, finalFields, token);
                return (run, fields, sent, table, treeFields);
            }, token);
            if (token.IsCancellationRequested || disposed) return;
            preview = completed.run;
            TraceChanges(request, preview.RequestSteps);
            TraceChanges(response, preview.ResponseSteps);
            available = completed.fields;
            prepared = completed.sent;
            display = completed.table;
            BuildCards();
            if (editing)
            {
                SetTreeFields(completed.treeFields!);
                ShowFields();
                ShowResult();
            }
            else
            {
                ShowOverview();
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
