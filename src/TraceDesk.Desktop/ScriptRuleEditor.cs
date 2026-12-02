using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.Win32;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

internal sealed class ScriptRuleEditor : DockPanel, IDisposable
{
    private static readonly string[] MatchModes = ["Exact", "Mask", "Regex"];
    private static readonly string[] ModeLabels = ["Точный URL", "Маска", "Регулярное выражение"];
    private static readonly string[] HttpMethods = ["ANY", "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "CONNECT"];

    private readonly RuleEngine engine;
    private readonly Action<string, string> appendLog;
    private readonly Action saveRule;
    private bool closed;
    internal string RuleId { get; }

    internal ScriptRuleEditor(MainWindow owner, RuleEngine engine, ScriptRule rule, bool editing)
    {
        this.engine = engine;
        RuleId = rule.Id;
        var root = this;
        Margin = new Thickness(12, 8, 12, 10);
        bool persisted = editing;
        bool lastSavedEnabled = rule.Enabled;

        var name = Ui.Text(rule.Name);
        var pattern = Ui.Text(rule.Pattern);
        var method = Ui.Choices(HttpMethods, rule.Method);
        method.IsEditable = true;
        method.Text = rule.Method;
        var match = Ui.Choices(ModeLabels, ModeLabels[Math.Max(0, Array.IndexOf(MatchModes, rule.MatchKind))]);
        var format = Ui.Choices([ScriptRule.NativeFormat, ScriptRule.ProxymanFormat], rule.Format);
        var enabled = new CheckBox
        {
            Content = "Правило включено", IsChecked = rule.Enabled, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        AutomationProperties.SetName(name, "Название скрипта");
        AutomationProperties.SetName(pattern, "URL скрипта");
        AutomationProperties.SetName(method, "HTTP-метод");
        AutomationProperties.SetName(match, "Сопоставление URL");
        AutomationProperties.SetName(format, "Формат скрипта");
        method.Width = 112;
        format.Width = 105;
        format.ToolTip = "Proxyman · onRequest / onResponse для локальных HTTP-обменов";

        var form = new StackPanel();
        var heading = new DockPanel();
        var headerActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        headerActions.Children.Add(new Label { Content = "Формат", Target = format, VerticalAlignment = VerticalAlignment.Center });
        headerActions.Children.Add(format);
        Ui.Dock(heading, headerActions, Dock.Right);
        heading.Children.Add(new TextBlock
        {
            Text = "Правило сопоставления", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis
        });
        form.Children.Add(heading);
        var fields = new Grid();
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var nameField = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var urlField = new StackPanel();
        Ui.Field(nameField, "Название", name);
        Ui.Field(urlField, "URL", pattern);
        fields.Children.Add(nameField);
        Grid.SetColumn(urlField, 1);
        fields.Children.Add(urlField);
        form.Children.Add(fields);

        var options = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        options.Children.Add(new Label { Content = "Метод", Target = method, VerticalAlignment = VerticalAlignment.Center });
        options.Children.Add(method);
        options.Children.Add(match);
        var hint = new TextBlock { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        options.Children.Add(hint);
        form.Children.Add(options);
        void SetHint() => hint.Text = match.SelectedIndex switch
        {
            1 => "* — любое число символов, ? — один символ",
            2 => "Выражение применяется к полному URL",
            _ => "Полный URL с параметрами запроса"
        };
        SetHint();
        match.SelectionChanged += (_, _) => SetHint();
        var ruleCard = new Border
        {
            Child = form, Padding = new Thickness(12, 9, 12, 8), Margin = new Thickness(0, 0, 0, 10),
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1)
        };
        ruleCard.SetResourceReference(Border.BackgroundProperty, "SurfaceAlt");
        ruleCard.SetResourceReference(Border.BorderBrushProperty, "Line");
        Ui.Dock(root, ruleCard, Dock.Top);

        var request = new ScriptCodeEditor(rule.RequestCode, "Код обработчика запроса");
        var response = new ScriptCodeEditor(rule.ResponseCode, "Код обработчика ответа");
        var imported = new ScriptCodeEditor(rule.ProxymanCode, "Код скрипта Proxyman");
        var requestTab = MainWindow.Tab("Запрос", request);
        var responseTab = MainWindow.Tab("Ответ", response);
        var importedTab = MainWindow.Tab("JavaScript", imported);
        var tabs = new TabControl();
        tabs.Items.Add(requestTab);
        tabs.Items.Add(responseTab);
        tabs.Items.Add(importedTab);
        tabs.SelectedItem = string.IsNullOrWhiteSpace(rule.RequestCode) && !string.IsNullOrWhiteSpace(rule.ResponseCode)
            ? responseTab : requestTab;
        JsonTextView.InstallTextSearch(request, requestTab);
        JsonTextView.InstallTextSearch(response, responseTab);
        JsonTextView.InstallTextSearch(imported, importedTab);

        var importFile = Ui.Button(IconKind.Import, "Открыть .js…", () =>
        {
            var file = new OpenFileDialog { Filter = "JavaScript (*.js)|*.js", CheckFileExists = true };
            if (file.ShowDialog(owner) != true) return;
            try
            {
                if (new FileInfo(file.FileName).Length > 128 * 1024)
                    throw new IOException("Код скрипта превышает лимит 128 КиБ.");
                var code = File.ReadAllText(file.FileName);
                imported.Document.Replace(0, imported.Document.TextLength, code);
                imported.Focus();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(owner, ex.Message, "Импорт JavaScript", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        });
        headerActions.Children.Add(importFile);
        headerActions.Children.Add(enabled);

        bool IsProxyman() => Equals(format.SelectedItem, ScriptRule.ProxymanFormat);
        object? lastNativeTab = tabs.SelectedItem;
        void SetFormat()
        {
            bool proxyman = IsProxyman();
            if (proxyman && tabs.SelectedItem is TabItem selected && selected != importedTab)
                lastNativeTab = selected;
            var native = proxyman ? Visibility.Collapsed : Visibility.Visible;
            var compatible = proxyman ? Visibility.Visible : Visibility.Collapsed;
            requestTab.Visibility = responseTab.Visibility = native;
            importFile.Visibility = importedTab.Visibility = compatible;
            tabs.SelectedItem = proxyman ? importedTab : lastNativeTab ?? requestTab;
        }
        SetFormat();

        var console = Ui.Text("", multiline: true, readOnly: true);
        AutomationProperties.SetName(console, "Вывод скрипта");
        console.BorderThickness = new Thickness(0);
        console.Visibility = Visibility.Collapsed;
        var empty = new TextBlock
        {
            Text = "Сообщения console.log появятся при выполнении правила.",
            Padding = new Thickness(16), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var consoleBody = new Grid();
        consoleBody.Children.Add(console);
        consoleBody.Children.Add(empty);
        var consolePane = new DockPanel();
        consolePane.SetResourceReference(DockPanel.BackgroundProperty, "Canvas");
        var consoleBar = new DockPanel { Margin = new Thickness(8, 3, 5, 3) };
        var clear = Ui.Button(IconKind.Clear, "Очистить", () => console.Clear());
        clear.IsEnabled = false;
        Ui.Dock(consoleBar, clear, Dock.Right);
        consoleBar.Children.Add(new TextBlock { Text = "Консоль", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        Ui.Dock(consolePane, consoleBar, Dock.Top);
        consolePane.Children.Add(consoleBody);
        console.TextChanged += (_, _) =>
        {
            bool hasOutput = console.Text.Length > 0;
            clear.IsEnabled = hasOutput;
            empty.Visibility = hasOutput ? Visibility.Collapsed : Visibility.Visible;
            console.Visibility = hasOutput ? Visibility.Visible : Visibility.Collapsed;
        };
        void AppendLog(string id, string line)
        {
            if (id != RuleId) return;
            Dispatcher.InvokeAsync(() =>
            {
                if (closed) return;
                if (console.Text.Length > 64_000) console.Clear();
                console.AppendText(line + Environment.NewLine);
                console.ScrollToEnd();
            }, DispatcherPriority.Background);
        }
        var workspace = new Grid();
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 350 });
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star), MinWidth = 180 });
        workspace.Children.Add(tabs);
        var splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = System.Windows.Media.Brushes.Transparent
        };
        AutomationProperties.SetName(splitter, "Ширина консоли");
        Grid.SetColumn(splitter, 1);
        workspace.Children.Add(splitter);
        Grid.SetColumn(consolePane, 2);
        workspace.Children.Add(consolePane);

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        void SetStatus(string text, string brush = "Muted")
        {
            status.Text = text;
            status.SetResourceReference(TextBlock.ForegroundProperty, brush);
        }
        void MarkChanged() => SetStatus("Есть несохранённые изменения");
        foreach (var field in new[] { name, pattern }) field.TextChanged += (_, _) => MarkChanged();
        method.SelectionChanged += (_, _) => MarkChanged();
        method.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => MarkChanged()));
        foreach (var editor in new[] { request, response, imported }) editor.TextChanged += (_, _) => MarkChanged();
        enabled.Checked += (_, _) => MarkChanged();
        enabled.Unchecked += (_, _) => MarkChanged();
        match.SelectionChanged += (_, _) => MarkChanged();
        format.SelectionChanged += (_, _) => { SetFormat(); MarkChanged(); };
        SetStatus(editing ? "Правило сохранено" : "Новый скрипт");

        bool ValidateCode()
        {
            if (IsProxyman())
            {
                try { RuleEngine.CheckScript(ReadRule()); }
                catch (ArgumentException ex)
                {
                    SetStatus(ex.Message, "Error");
                    return false;
                }
                return true;
            }
            foreach (var (stage, editor, tab) in new[] { ("Запрос", request, requestTab), ("Ответ", response, responseTab) })
            {
                try { RuleEngine.CheckScript(new ScriptRule { RequestCode = editor.Text }); }
                catch (ArgumentException ex)
                {
                    tabs.SelectedItem = tab;
                    SetStatus(stage + " · " + ex.Message, "Error");
                    return false;
                }
            }
            return true;
        }

        ScriptRule ReadRule() => new()
        {
            Id = RuleId, Name = name.Text.Trim(), Method = method.Text.Trim().ToUpperInvariant(),
            Pattern = pattern.Text, MatchKind = MatchModes[match.SelectedIndex], Enabled = enabled.IsChecked == true,
            Format = IsProxyman() ? ScriptRule.ProxymanFormat : ScriptRule.NativeFormat,
            RequestCode = request.Text, ResponseCode = response.Text, ProxymanCode = imported.Text
        };

        void SaveChanges()
        {
            var updated = ReadRule();
            if (updated.Name.Length == 0 || updated.Method.Length == 0 || string.IsNullOrWhiteSpace(updated.Pattern))
            {
                SetStatus("Укажите название, метод и условие URL.", "Error");
                return;
            }
            if (!ValidateCode()) return;
            try
            {
                var config = engine.Read();
                int index = config.Scripts.FindIndex(item => item.Id == updated.Id);
                if (index < 0)
                {
                    if (persisted)
                    {
                        SetStatus("Правило удалено из списка скриптов.", "Error");
                        return;
                    }
                    config.Scripts.Add(updated);
                }
                else
                {
                    if (updated.Enabled == lastSavedEnabled)
                        updated.Enabled = config.Scripts[index].Enabled;
                    config.Scripts[index] = updated;
                }
                engine.Save(config);
                persisted = true;
                lastSavedEnabled = updated.Enabled;
                enabled.IsChecked = updated.Enabled;
                SetStatus("Правило сохранено", "SocketOutgoing");
                owner.ScriptSaved(updated, this);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException or InvalidOperationException)
            {
                SetStatus(ex.Message, "Error");
            }
        }

        var footer = new DockPanel { Margin = new Thickness(0, 9, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Button("Проверить синтаксис", () =>
        {
            if (ValidateCode()) SetStatus("Синтаксис проверен", "SocketOutgoing");
        }));
        buttons.Children.Add(Ui.Button("Пробный запуск…", () =>
        {
            if (ValidateCode()) ScriptPreviewDialog.Show(owner, ReadRule());
        }));
        buttons.Children.Add(Ui.Button("Закрыть", () => owner.CloseWorkspace(this)));
        saveRule = SaveChanges;
        var save = Ui.Primary(Ui.Button(IconKind.Save, "Сохранить", Save));
        save.ToolTip = "Сохранить (Ctrl+S)";
        buttons.Children.Add(save);
        Ui.Dock(footer, buttons, Dock.Right);
        footer.Children.Add(status);
        Ui.Dock(root, footer, Dock.Bottom);
        root.Children.Add(workspace);
        appendLog = AppendLog;
        engine.ScriptConsole += appendLog;
    }

    internal void Save() => saveRule();

    public void Dispose()
    {
        closed = true;
        engine.ScriptConsole -= appendLog;
    }

}
