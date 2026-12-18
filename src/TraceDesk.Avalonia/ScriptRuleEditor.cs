using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class ScriptRuleEditor : Grid, IDisposable
{
    internal const string HooksLabel = "JavaScript Hooks";
    private readonly RuleEngine engine;
    private readonly Action<string, string> appendLog;
    private readonly ScriptBuilderEditor builder;
    private bool disposed;

    internal ScriptRuleEditor(Window owner, RuleEngine engine, ScriptRule rule, bool editing, bool newFromExchange,
        Action<ScriptRule> saved, Action close, Exchange? source, Action<ScriptRule, Exchange?> openExampleDraft,
        Func<Exchange[]> journal, Action<Exchange> openJournal)
    {
        this.engine = engine;
        Margin = new Thickness(12, 8, 12, 10);
        RowDefinitions = new RowDefinitions("Auto,*,Auto");
        RowSpacing = 8;
        var fields = new ToolRuleFields(rule, rule.Pattern, rule.MatchKind);
        var warning = new ToolDisabledWarning(engine, RuleTool.Scripts, _ => fields.Enabled.IsChecked == true);
        fields.Enabled.IsCheckedChanged += (_, _) => warning.Refresh();
        var header = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
        warning.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetColumnSpan(warning, 2);
        Add(this, header, 0);

        var request = new ToolTextEditor("Код обработчика запроса", editable: true, "JavaScript", lineNumbers: true) { Text = rule.RequestCode };
        var response = new ToolTextEditor("Код обработчика ответа", editable: true, "JavaScript", lineNumbers: true) { Text = rule.ResponseCode };
        var imported = new ToolTextEditor($"Код скрипта {HooksLabel}", editable: true, "JavaScript", lineNumbers: true) { Text = rule.ProxymanCode };
        foreach (var editor in new[] { request, response, imported })
            foreach (var margin in editor.TextArea.LeftMargins)
                margin.Margin = new Thickness(0, 0, 6, 0);
        var requestTab = Button("Запрос", null);
        var responseTab = Button("Ответ", null);
        requestTab.Click += (_, _) => SelectStage(false);
        responseTab.Click += (_, _) => SelectStage(true);
        var nativeTabs = Row(requestTab, responseTab);
        var nativeEditors = new Grid { Children = { request, response } };
        void SelectStage(bool showResponse)
        {
            request.IsVisible = !showResponse;
            response.IsVisible = showResponse;
            requestTab.Classes.Set("primary", !showResponse);
            responseTab.Classes.Set("primary", showResponse);
        }
        SelectStage(request.Text.Length == 0 && response.Text.Length != 0);
        const string builderLabel = "Конструктор";
        var format = Choices([builderLabel, ScriptRule.NativeFormat, HooksLabel], rule.Format switch
        {
            ScriptRule.BuilderFormat => builderLabel,
            ScriptRule.HooksFormat => HooksLabel,
            _ => rule.Format
        }, "Формат скрипта");
        format.MinWidth = 138;
        format.HorizontalAlignment = HorizontalAlignment.Stretch;
        var formatPanel = Panel(format);
        formatPanel.VerticalAlignment = VerticalAlignment.Top;
        formatPanel.Padding = new Thickness(8, 3);
        Add(header, formatPanel, 0);
        Add(header, fields.View, 0, 1);
        Add(header, warning, 1);
        const string compatibility = "Поддерживает скрипты Proxyman с функциями onRequest и onResponse.";
        var help = Note(compatibility);
        help.TextWrapping = TextWrapping.NoWrap;
        help.TextTrimming = TextTrimming.CharacterEllipsis;
        help.Margin = new Thickness(8, 0, 8, 0);
        ToolTip.SetTip(help, compatibility);
        var status = Note();
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var openFile = Button("Открыть .js…", async () =>
        {
            try
            {
                var files = await owner.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Открыть JavaScript", FileTypeFilter = [new FilePickerFileType("JavaScript") { Patterns = ["*.js"] }]
                });
                if (disposed || files.FirstOrDefault() is not { } file) return;
                await using var stream = await file.OpenReadAsync();
                var bytes = new byte[128 * 1024 + 1];
                int length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false);
                if (length == bytes.Length) throw new IOException("Код скрипта превышает лимит 128 КиБ.");
                if (disposed) return;
                using var reader = new StreamReader(new MemoryStream(bytes, 0, length), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                imported.ReplaceText(await reader.ReadToEndAsync());
                imported.Focus();
            }
            catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); }
        }, icon: "Folder");
        var onRequest = new CheckBox { Content = "Запрос", IsChecked = rule.ProxymanRequest };
        var onResponse = new CheckBox { Content = "Ответ", IsChecked = rule.ProxymanResponse };
        var examples = Button("Примеры…", async () =>
        {
            bool compatible = IsHooks();
            bool separateDraft = compatible && !string.IsNullOrWhiteSpace(imported.Text);
            if (await ScriptExamples.Choose(owner, compatible, onRequest.IsChecked == true,
                onResponse.IsChecked == true, separateDraft) is not { } example || disposed) return;
            if (separateDraft)
            {
                openExampleDraft(new ScriptRule { Name = example.Title, Enabled = false, Pattern = fields.Url,
                    Method = fields.MethodValue, MatchKind = fields.MatchKind, Format = ScriptRule.HooksFormat,
                    ProxymanCode = example.CompatibleCode, ProxymanRequest = !example.Response, ProxymanResponse = example.Response }, source);
                return;
            }
            var editor = compatible ? imported : example.Response ? response : request;
            if (!compatible) SelectStage(example.Response);
            string snippet = compatible ? example.CompatibleCode : example.NativeCode;
            editor.Document.Replace(editor.SelectionStart, editor.SelectionLength, snippet + Environment.NewLine);
            editor.Focus();
        }, icon: "Script");
        void UpdateExamples() => examples.IsEnabled = !IsHooks() || onRequest.IsChecked == true || onResponse.IsChecked == true;
        onRequest.IsCheckedChanged += (_, _) => UpdateExamples();
        onResponse.IsCheckedChanged += (_, _) => UpdateExamples();
        builder = new ScriptBuilderEditor(owner, rule, fields, source, journal, openJournal);

        bool IsHooks() => Equals(format.SelectedItem, HooksLabel);
        bool IsBuilder() => Equals(format.SelectedItem, builderLabel);
        var workspace = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 5 };
        var stageLabel = Label("Обработчики");
        var stages = Row(stageLabel, onRequest, onResponse);
        stages.Spacing = 12;
        var code = new Grid { Children = { nativeEditors, imported } };
        var console = new ToolTextEditor("Вывод скрипта", editable: false, language: "") { IsVisible = false, WordWrap = true };
        var (panes, toggleConsole) = BuildCodePanes(code, console);
        var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
        Add(toolbar, nativeTabs, 0);
        Add(toolbar, stages, 0);
        Add(toolbar, help, 0, 1);
        Add(toolbar, Row(examples, openFile, toggleConsole), 0, 2);
        toolbar.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width / stageLabel.FontSize;
            stageLabel.IsVisible = width >= 54;
            help.Text = width switch
            {
                < 54 => "",
                < 82 => "Совместимо с Proxyman",
                _ => compatibility
            };
        };
        Add(workspace, toolbar, 0);
        Add(workspace, panes, 1);
        Add(this, workspace, 1);
        Add(this, builder, 1);
        var validate = Button("Проверить синтаксис", () => Run(() =>
        {
            Validate(ReadRule());
            Message(status, "Синтаксис проверен", "SocketOutgoing");
        }), icon: "Check");
        var export = Button("В JavaScript…", () => Run(() =>
        {
            var updated = ReadRule();
            Validate(updated);
            openExampleDraft(ScriptBuilder.Export(updated), builder.SampleEntry);
        }), icon: "Script");
        var previewButton = Button("Пробный запуск…", Preview);
        void UpdatePreviewButton()
        {
            bool compare = IsBuilder() && builder.HasSample;
            previewButton.Content = compare ? Row(new IconGlyph { Kind = "Compare" }, Label("Сравнить")) : "Пробный запуск…";
            AutomationProperties.SetName(previewButton, compare ? "Сравнить до и после" : "Пробный запуск…");
            ToolTip.SetTip(previewButton, compare ? "Сравнить до и после" : null);
        }
        builder.SampleChanged += UpdatePreviewButton;
        void SetFormat()
        {
            bool compatible = IsHooks();
            bool visual = IsBuilder();
            builder.ArrangeHeader(visual, Bounds.Height);
            workspace.IsVisible = validate.IsVisible = !visual;
            builder.IsVisible = export.IsVisible = visual;
            if (visual) builder.Activate();
            UpdatePreviewButton();
            UpdateExamples();
            openFile.IsVisible = stages.IsVisible = imported.IsVisible = help.IsVisible = compatible;
            nativeTabs.IsVisible = nativeEditors.IsVisible = !compatible;
            ToolTip.SetTip(format, compatible ? compatibility : null);
        }
        SetFormat();
        SizeChanged += (_, e) => builder.ArrangeHeader(IsBuilder(), e.NewSize.Height);

        string? baseline = editing ? JsonSerializer.Serialize(rule) : null;
        bool lastEnabled = rule.Enabled;
        var savedDraft = ReadDraft();
        var save = Button("Сохранить", null, primary: true, icon: "Save");
        save.Click += (_, _) => Save();
        void MarkChanged()
        {
            if (IsBuilder() && builder.Adding)
            {
                save.IsEnabled = false;
                Message(status, ScriptBuilderEditor.FinishDraft);
                return;
            }
            save.IsEnabled = newFromExchange || ReadDraft() != savedDraft;
            Message(status, save.IsEnabled ? "Есть несохранённые изменения" : baseline != null ? "Правило сохранено" : "Новый скрипт");
        }
        fields.Changed += MarkChanged;
        builder.Changed += MarkChanged;
        format.SelectionChanged += (_, _) => { SetFormat(); MarkChanged(); };
        onRequest.IsCheckedChanged += (_, _) => MarkChanged();
        onResponse.IsCheckedChanged += (_, _) => MarkChanged();
        foreach (var editor in new[] { request, response, imported }) editor.TextChanged += (_, _) => MarkChanged();
        MarkChanged();

        ((string Name, string Url, string Method, string Match, bool Enabled) Rule, int Format, bool OnRequest, bool OnResponse,
            string Request, string Response, string Imported, int BuilderRevision) ReadDraft() =>
            (fields.Draft, format.SelectedIndex, onRequest.IsChecked == true, onResponse.IsChecked == true, request.Text,
                response.Text, imported.Text, builder.Revision);

        ScriptRule ReadRule()
        {
            var updated = new ScriptRule
            {
                Id = rule.Id, Pattern = fields.Url, MatchKind = fields.MatchKind,
                Format = IsBuilder() ? ScriptRule.BuilderFormat : IsHooks() ? ScriptRule.HooksFormat : ScriptRule.NativeFormat,
                ProxymanRequest = onRequest.IsChecked == true, ProxymanResponse = onResponse.IsChecked == true,
                RequestCode = request.Text, ResponseCode = response.Text, ProxymanCode = imported.Text
            };
            fields.Apply(updated);
            builder.Apply(updated);
            return updated;
        }

        void Validate(ScriptRule updated)
        {
            if (!IsHooks() && !IsBuilder())
            {
                foreach (var (stage, editor) in new[] { ("Запрос", request), ("Ответ", response) })
                {
                    try { RuleEngine.CheckScript(new ScriptRule { RequestCode = editor.Text }); }
                    catch (ArgumentException ex)
                    {
                        SelectStage(editor == response);
                        editor.Focus();
                        throw new ArgumentException(stage + " · " + ex.Message, ex);
                    }
                }
            }
            else RuleEngine.CheckScript(updated);
        }

        void Run(Action operation)
        {
            try { operation(); }
            catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); }
        }

        void Save()
        {
            if (!save.IsEnabled) return;
            Run(SaveRule);
        }

        void SaveRule()
        {
            var updated = ReadRule();
            Validate(updated);
            var set = engine.Read();
            int index = set.Scripts.FindIndex(item => item.Id == updated.Id);
            if (index < 0)
            {
                if (baseline != null) throw new InvalidOperationException("Правило удалено из списка скриптов.");
                set.Scripts.Add(updated);
            }
            else
            {
                var current = set.Scripts[index];
                bool enabled = current.Enabled;
                current.Enabled = lastEnabled;
                if (JsonSerializer.Serialize(current) != baseline)
                    throw new InvalidOperationException("Скрипт изменился после открытия. Откройте актуальную версию из списка.");
                if (updated.Enabled == lastEnabled) updated.Enabled = enabled;
                set.Scripts[index] = updated;
            }
            engine.Save(set);
            builder.Saved();
            lastEnabled = updated.Enabled;
            baseline = JsonSerializer.Serialize(updated);
            fields.Enabled.IsChecked = updated.Enabled;
            newFromExchange = false;
            savedDraft = ReadDraft();
            save.IsEnabled = false;
            saved(updated);
            Message(status, "Правило сохранено", "SocketOutgoing");
        }
        async void Preview()
        {
            try
            {
                if (IsBuilder() && builder.HasSample)
                {
                    await builder.ShowComparison();
                    return;
                }
                var updated = ReadRule();
                Validate(updated);
                await ToolScriptPreview.Show(owner, updated, IsBuilder() ? null : source);
            }
            catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); }
        }

        Add(this, Footer(status, validate, export, previewButton,
            Button("Закрыть", close, icon: "Close"), save), 2);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!IsSave(e)) return;
            e.Handled = true;
            Save();
        }, RoutingStrategies.Tunnel);

        appendLog = (id, line) =>
        {
            if (id != rule.Id) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (disposed) return;
                if (console.Text.Length > 64_000) console.Text = "";
                console.Document.Insert(console.Document.TextLength, line + Environment.NewLine);
                console.ScrollToEnd();
            }, DispatcherPriority.Background);
        };
        engine.ScriptConsole += appendLog;
    }

    private static (Grid Panes, Button Toggle) BuildCodePanes(Control code, ToolTextEditor console)
    {
        var empty = Note("Здесь появятся сообщения console.log при выполнении правила.");
        empty.Margin = new Thickness(12);
        empty.TextAlignment = TextAlignment.Center;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        var clear = Button("Очистить", () => console.Text = "", icon: "Clear");
        clear.IsEnabled = false;
        console.TextChanged += (_, _) =>
        {
            bool hasOutput = console.Text.Length != 0;
            clear.IsEnabled = console.IsVisible = hasOutput;
            empty.IsVisible = !hasOutput;
        };
        var title = Label("Консоль");
        title.FontWeight = FontWeight.SemiBold;
        DockPanel.SetDock(clear, Dock.Right);
        var output = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 6 };
        Add(output, new DockPanel { Children = { clear, title } }, 0);
        Add(output, console, 1);
        Add(output, empty, 1);

        var panes = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,8,1.2*") };
        panes.ColumnDefinitions[0].MinWidth = 350;
        panes.ColumnDefinitions[2].MinWidth = 200;
        var editor = Panel(code, "Surface");
        var log = Panel(output, "Surface");
        editor.Padding = log.Padding = new Thickness(8);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        AutomationProperties.SetName(splitter, "Ширина консоли");
        Add(panes, editor, 0);
        Add(panes, splitter, 0, 1);
        Add(panes, log, 0, 2);

        var toggle = Button("Скрыть консоль", null, icon: "LayoutRight");
        toggle.Click += (_, _) =>
        {
            bool show = !log.IsVisible;
            log.IsVisible = splitter.IsVisible = show;
            Grid.SetColumnSpan(editor, show ? 1 : 3);
            string action = show ? "Скрыть консоль" : "Показать консоль";
            toggle.Content = Row(new IconGlyph { Kind = "LayoutRight" }, Label(action));
            AutomationProperties.SetName(toggle, action);
            if (show) console.ScrollToEnd();
        };
        return (panes, toggle);
    }

    public void Dispose()
    {
        disposed = true;
        builder.Dispose();
        engine.ScriptConsole -= appendLog;
    }
}
