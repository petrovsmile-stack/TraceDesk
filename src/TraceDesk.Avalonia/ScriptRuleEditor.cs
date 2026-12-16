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
        var fields = new ToolRuleFields(rule, rule.Pattern, rule.MatchKind, script: true);
        var warning = new ToolDisabledWarning(engine, RuleTool.Scripts, _ => fields.Enabled.IsChecked == true);
        fields.Enabled.IsCheckedChanged += (_, _) => warning.Refresh();
        var header = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        warning.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetColumnSpan(warning, 2);
        Add(header, fields.View, 0);
        Add(header, warning, 1);
        Add(this, header, 0);

        var request = new ToolTextEditor("Код обработчика запроса", editable: true, "JavaScript", lineNumbers: true) { Text = rule.RequestCode };
        var response = new ToolTextEditor("Код обработчика ответа", editable: true, "JavaScript", lineNumbers: true) { Text = rule.ResponseCode };
        var imported = new ToolTextEditor("Код скрипта Proxyman", editable: true, "JavaScript", lineNumbers: true) { Text = rule.ProxymanCode };
        var nativeTabs = new[] { Tab("Запрос", request), Tab("Ответ", response) };
        var compatibilityTab = Tab("JavaScript", imported);
        var tabs = new TabControl();
        int nativeIndex = request.Text.Length == 0 && response.Text.Length != 0 ? 1 : 0;
        const string builderLabel = "Конструктор";
        var format = Choices([builderLabel, ScriptRule.NativeFormat, ScriptRule.ProxymanFormat],
            rule.Format == ScriptRule.BuilderFormat ? builderLabel : rule.Format, "Формат скрипта");
        var help = Note();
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
        });
        var formatBar = new DockPanel();
        var onRequest = new CheckBox { Content = "Запрос", IsChecked = rule.ProxymanRequest };
        var onResponse = new CheckBox { Content = "Ответ", IsChecked = rule.ProxymanResponse };
        var examples = Button("Примеры…", async () =>
        {
            bool compatible = IsProxyman();
            bool separateDraft = compatible && !string.IsNullOrWhiteSpace(imported.Text);
            if (await ScriptExamples.Choose(owner, compatible, onRequest.IsChecked == true,
                onResponse.IsChecked == true, separateDraft) is not { } example || disposed) return;
            if (separateDraft)
            {
                openExampleDraft(new ScriptRule { Name = example.Title, Enabled = false, Pattern = fields.Url,
                    Method = fields.MethodValue, MatchKind = fields.MatchKind, Format = ScriptRule.ProxymanFormat,
                    ProxymanCode = example.CompatibleCode, ProxymanRequest = !example.Response, ProxymanResponse = example.Response }, source);
                return;
            }
            var editor = compatible ? imported : example.Response ? response : request;
            if (!compatible) tabs.SelectedIndex = example.Response ? 1 : 0;
            string snippet = compatible ? example.CompatibleCode : example.NativeCode;
            editor.Document.Replace(editor.SelectionStart, editor.SelectionLength, snippet + Environment.NewLine);
            editor.Focus();
        });
        var formatLabel = Label("Формат");
        var selectors = Row(formatLabel, format, examples, openFile, onRequest, onResponse);
        void UpdateExamples() => examples.IsEnabled = !IsProxyman() || onRequest.IsChecked == true || onResponse.IsChecked == true;
        onRequest.IsCheckedChanged += (_, _) => UpdateExamples();
        onResponse.IsCheckedChanged += (_, _) => UpdateExamples();
        DockPanel.SetDock(selectors, Dock.Left);
        help.Margin = new Thickness(8, 0, 0, 0);
        formatBar.Children.Add(selectors);
        formatBar.Children.Add(help);
        var formatPanel = Panel(formatBar);
        formatPanel.VerticalAlignment = VerticalAlignment.Top;
        Add(header, formatPanel, 2);
        builder = new ScriptBuilderEditor(owner, rule, fields, source, journal, openJournal);

        bool IsProxyman() => Equals(format.SelectedItem, ScriptRule.ProxymanFormat);
        bool IsBuilder() => Equals(format.SelectedItem, builderLabel);
        var workspace = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,6,1.2*") };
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
            bool compatible = IsProxyman();
            bool visual = IsBuilder();
            fields.UseCompactHeader(visual);
            builder.ArrangeHeader(visual, Bounds.Height);
            Grid.SetRow(formatPanel, visual ? 0 : 2);
            Grid.SetColumnSpan(formatPanel, visual ? 1 : 2);
            Grid.SetColumn(fields.View, visual ? 1 : 0);
            Grid.SetColumnSpan(fields.View, visual ? 1 : 2);
            formatPanel.Margin = visual ? new Thickness(0, 0, 6, 0) : new Thickness(0, 8, 0, 0);
            formatPanel.Padding = visual ? new Thickness(8, 3) : new Thickness(12, 9);
            workspace.IsVisible = formatLabel.IsVisible = help.IsVisible = examples.IsVisible = validate.IsVisible = !visual;
            builder.IsVisible = export.IsVisible = visual;
            if (visual) builder.Activate();
            UpdatePreviewButton();
            UpdateExamples();
            if (compatible && tabs.SelectedItem is TabItem selected && Array.IndexOf(nativeTabs, selected) >= 0)
                nativeIndex = tabs.SelectedIndex;
            openFile.IsVisible = compatible;
            onRequest.IsVisible = onResponse.IsVisible = compatible;
            help.Text = compatible ? "onRequest / onResponse · Proxyman" : "Обработчики запроса и ответа · TraceDesk";
            tabs.ItemsSource = compatible ? [compatibilityTab] : nativeTabs;
            tabs.SelectedIndex = compatible ? 0 : nativeIndex;
        }
        SetFormat();
        SizeChanged += (_, e) => builder.ArrangeHeader(IsBuilder(), e.NewSize.Height);

        var console = new ToolTextEditor("Вывод скрипта", editable: false, language: "") { IsVisible = false, WordWrap = true };
        var empty = Note("Сообщения console.log появятся при выполнении правила.");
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
        var consoleTitle = Label("Консоль");
        consoleTitle.FontWeight = FontWeight.SemiBold;
        DockPanel.SetDock(clear, Dock.Right);
        var consoleBar = new DockPanel { Children = { clear, consoleTitle }, Margin = new Thickness(8, 3) };
        var consolePane = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Add(consolePane, consoleBar, 0);
        Add(consolePane, console, 1);
        Add(consolePane, empty, 1);
        workspace.ColumnDefinitions[0].MinWidth = 350;
        workspace.ColumnDefinitions[2].MinWidth = 185;
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        AutomationProperties.SetName(splitter, "Ширина консоли");
        Add(workspace, tabs, 0);
        Add(workspace, splitter, 0, 1);
        Add(workspace, consolePane, 0, 2);
        Add(this, workspace, 1);
        Add(this, builder, 1);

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
                Format = IsBuilder() ? ScriptRule.BuilderFormat : IsProxyman() ? ScriptRule.ProxymanFormat : ScriptRule.NativeFormat,
                ProxymanRequest = onRequest.IsChecked == true, ProxymanResponse = onResponse.IsChecked == true,
                RequestCode = request.Text, ResponseCode = response.Text, ProxymanCode = imported.Text
            };
            fields.Apply(updated);
            builder.Apply(updated);
            return updated;
        }

        void Validate(ScriptRule updated)
        {
            if (!IsProxyman() && !IsBuilder())
            {
                foreach (var (index, editor) in new[] { (0, request), (1, response) })
                {
                    try { RuleEngine.CheckScript(new ScriptRule { RequestCode = editor.Text }); }
                    catch (ArgumentException ex)
                    {
                        tabs.SelectedIndex = index;
                        editor.Focus();
                        throw new ArgumentException(nativeTabs[index].Header + " · " + ex.Message, ex);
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

    public void Dispose()
    {
        disposed = true;
        builder.Dispose();
        engine.ScriptConsole -= appendLog;
    }
}
