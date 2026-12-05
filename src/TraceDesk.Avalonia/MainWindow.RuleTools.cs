using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private sealed record PauseRow(PendingPause Pause)
    {
        public override string ToString() =>
            $"{(Pause.Stage == "Response" ? "Ответ" : "Запрос")}   {Pause.RequestMethod}   {Pause.RequestUrl}";
    }

    private readonly Dictionary<RuleTool, Button> ruleIndicators = [];
    private readonly DispatcherTimer pauseBlink = new() { Interval = TimeSpan.FromMilliseconds(175) };
    private readonly Dictionary<Guid, Window> pauseEditors = [];
    private readonly HashSet<Guid> knownPauses = [];
    private int blinkTicks;
    private Button pauseIndicator = null!;
    private ListBox? pauseList;
    private Window? pauseQueue;
    private Button? resumeAllPauses;
    private bool ruleToolsStopped;

    private void StartRuleTools()
    {
        pauseIndicator = Button("", () => OpenPauseQueue(null, new RoutedEventArgs()));
        pauseIndicator.Classes.Add("pauseIndicator");
        ToolTip.SetTip(pauseIndicator, "Открыть очередь пауз");
        ToolIndicators.Children.Add(pauseIndicator);
        foreach (var (kind, label) in new[]
        {
            (RuleTool.Breakpoints, "Брейкпоинты"), (RuleTool.Maps, "Подмены"), (RuleTool.Scripts, "Скрипты")
        })
        {
            var button = Button(label, () => OpenRuleList(kind));
            button.Classes.Add("ruleIndicator");
            ToolTip.SetTip(button, "Открыть список · " + ToolRuleList.Title(kind));
            ToolIndicators.Children.Add(button);
            ruleIndicators.Add(kind, button);
        }
        pauseBlink.Tick += (_, _) =>
        {
            if (--blinkTicks <= 0) StopPauseBlink();
            else pauseIndicator.Classes.Set("pulse", blinkTicks % 2 == 1);
        };
        session.Rules.RulesChanged += RuleConfigurationChanged;
        session.Rules.PendingChanged += PendingPausesChanged;
        RefreshRuleLists();
        RefreshPauses();
    }

    private void StopRuleTools()
    {
        ruleToolsStopped = true;
        session.Rules.RulesChanged -= RuleConfigurationChanged;
        session.Rules.PendingChanged -= PendingPausesChanged;
        StopPauseBlink();
        foreach (var editor in pauseEditors.Values.ToArray()) editor.Close();
        pauseQueue?.Close();
    }

    private void RuleConfigurationChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!ruleToolsStopped) RefreshRuleLists();
    });

    private void PendingPausesChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!ruleToolsStopped) RefreshPauses();
    });

    private void RefreshRuleLists(RuleTool? changed = null, string? selected = null)
    {
        var set = session.Rules.Read();
        foreach (var (kind, button) in ruleIndicators)
        {
            button.IsVisible = ToolRuleList.ToolEnabled(set, kind) && ToolRuleList.Rules(set, kind).Any(rule => rule.Enabled);
            if (workTabs.Find(tab => tab.Key == kind.ToString())?.Page is ToolRuleList list)
                list.Refresh(set, kind == changed ? selected : null);
        }
    }

    private void OpenBreakpoints(object? sender, RoutedEventArgs e) => OpenRuleList(RuleTool.Breakpoints);
    private void OpenMaps(object? sender, RoutedEventArgs e) => OpenRuleList(RuleTool.Maps);
    private void OpenScripts(object? sender, RoutedEventArgs e) => OpenRuleList(RuleTool.Scripts);

    private void OpenRuleList(RuleTool kind)
    {
        string key = kind.ToString();
        if (ActivateWorkspace(key)) return;
        AddWorkspace(new ToolRuleList(session.Rules, kind, rule =>
        {
            Run(() =>
            {
                switch (kind)
                {
                    case RuleTool.Breakpoints: _ = EditBreakpoint(rule as BreakpointRule); break;
                    case RuleTool.Maps: OpenMapEditor(rule as MapRule); break;
                    case RuleTool.Scripts: OpenScriptEditor(rule as ScriptRule); break;
                }
            });
        }, () => _ = EditScriptHosts()), ToolRuleList.Title(kind), key);
    }

    private async Task EditScriptHosts()
    {
        var input = Input(string.Join(Environment.NewLine, session.Rules.Read().ScriptHosts));
        input.AcceptsReturn = true;
        input.MinHeight = 170;
        input.MinWidth = 390;
        var status = Note();
        await Dialog("Тестовые хосты", new StackPanel
        {
            Spacing = 6, Children = { Field("По одному имени на строку", input), status }
        }, "Сохранить", validate: () =>
        {
            try
            {
                var set = session.Rules.Read();
                set.ScriptHosts = (input.Text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
                    StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                session.Rules.Save(set);
                return true;
            }
            catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); return false; }
        }, draft: () => input.Text);
    }

    private void EditSelectedMap(object? sender, RoutedEventArgs e)
    {
        if (Journal.SelectedItem is Exchange entry && CanSeedRule(entry)) Run(() => OpenMapEditor(entry: entry));
    }

    private static bool CanSeedRule(Exchange entry) => !entry.IsTunnel &&
        Uri.TryCreate(entry.Request.Url, UriKind.Absolute, out var address) && address.Scheme is "http" or "https";

    private MenuItem CreateJournalRuleMenu(Exchange entry)
    {
        return Submenu("Инструменты", "Tools",
            Command("Создать брейкпоинт…", () => EditBreakpoint(null, entry), icon: "Pause"),
            Command("Создать локальную подмену…", () => Run(() => OpenMapEditor(entry: entry)), "Map"),
            Command("Создать скрипт…", () => Run(() => OpenScriptEditor(entry: entry)), "Script"));
    }

    private void OpenMapEditor(MapRule? current = null, Exchange? entry = null)
    {
        var engine = session.Rules;
        var set = engine.Read();
        if (current != null) current = set.Maps.Find(rule => rule.Id == current.Id)
            ?? throw new InvalidOperationException("Правило удалено из списка подмен.");
        if (current == null && entry != null)
        {
            var matching = set.Maps.Where(map =>
                (map.Method == "ANY" || map.Method.Equals(entry.Request.Method, StringComparison.OrdinalIgnoreCase)) &&
                MatchesUrl(map, entry.Request.Url)).ToArray();
            current = matching.FirstOrDefault(map => map.Enabled) ?? matching.FirstOrDefault();
        }
        bool editing = current != null;
        var rule = current ?? new MapRule { Name = "Подмена", Pattern = "", Status = 200 };
        if (!editing && entry != null)
        {
            selectedDetails = entry.RetainDetails();
            rule.Name = entry.Request.Method + " " + entry.Path;
            rule.Method = entry.Request.Method;
            rule.Pattern = entry.Request.Url;
            rule.Status = entry.Response.Status is >= 200 and <= 599 ? entry.Response.Status : 200;
            rule.Headers = [.. entry.Response.Headers];
        }
        string key = editing ? "map:" + rule.Id : entry == null ? "map:" + rule.Id : "map:exchange:" + entry.Id;
        if (ActivateWorkspace(key)) return;
        MapRuleEditor editor = null!;
        editor = new MapRuleEditor(this, engine, rule, editing, entry, saved =>
        {
            ChangeWorkspaceKey(editor, "map:" + saved.Id);
            RenameWorkspace(editor, "Подмена · " + saved.Name);
            RefreshRuleLists(RuleTool.Maps, saved.Id);
        }, () => CloseWorkspace(editor));
        AddWorkspace(editor, editing ? "Подмена · " + rule.Name : "Новая подмена", key);

        static bool MatchesUrl(MapRule map, string url)
        {
            try { return map.MatchesUrl(url); }
            catch (Exception ex) when (ex is ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException)
            { return false; }
        }
    }

    private void OpenScriptEditor(ScriptRule? current = null, Exchange? entry = null)
    {
        var engine = session.Rules;
        bool editing = current != null;
        var rule = editing
            ? engine.Read().Scripts.Find(rule => rule.Id == current!.Id) ?? throw new InvalidOperationException("Правило удалено из списка скриптов.")
            : new ScriptRule { Name = "Новый скрипт", Pattern = entry?.Request.Url ?? TraceSession.SampleUrl };
        if (!editing && entry != null)
        {
            rule.Name = entry.Request.Method + " " + entry.Path;
            rule.Method = entry.Request.Method;
        }
        string key = editing || entry == null ? "script:" + rule.Id : "script:exchange:" + entry.Id;
        if (ActivateWorkspace(key)) return;
        ScriptRuleEditor editor = null!;
        editor = new ScriptRuleEditor(this, engine, rule, editing, !editing && entry != null, saved =>
        {
            ChangeWorkspaceKey(editor, "script:" + saved.Id);
            RenameWorkspace(editor, "Скрипт · " + saved.Name);
            RefreshRuleLists(RuleTool.Scripts, saved.Id);
        }, () => CloseWorkspace(editor));
        AddWorkspace(editor, editing ? "Скрипт · " + rule.Name : "Новый скрипт", key, editor.Dispose);
    }

    private async Task EditBreakpoint(BreakpointRule? current, Exchange? entry = null)
    {
        var engine = session.Rules;
        var rule = current ?? new BreakpointRule { Name = "Брейкпоинт" };
        if (current == null && entry != null && Uri.TryCreate(entry.Request.Url, UriKind.Absolute, out var address))
        {
            rule.Host = address.Authority;
            rule.Path = address.AbsolutePath;
            rule.Method = entry.Request.Method;
            rule.Name = rule.Method + " " + rule.Path;
        }
        var name = Input(rule.Name);
        var method = Method(rule.Method);
        var host = Input(rule.Host);
        var path = Input(rule.Path);
        var pattern = Input(rule.Pattern ?? "");
        string[] stages = ["Request", "Response", "Both"];
        string[] stageNames = ["Запрос", "Ответ", "Оба"];
        var stage = Choices(stageNames, stageNames[Math.Max(0, Array.IndexOf(stages, rule.Stage))], "Этап паузы");
        var enabled = new CheckBox { Content = "Правило включено", IsChecked = rule.Enabled };
        var warning = new ToolDisabledWarning(engine, RuleTool.Breakpoints, _ => enabled.IsChecked == true);
        enabled.IsCheckedChanged += (_, _) => warning.Refresh();
        var status = Note();
        var form = new StackPanel
        {
            Width = 530, Spacing = 6, Children =
            {
                Field("Название правила", name), enabled, warning, Field("Метод", method),
                rule.Pattern == null ? Field("Хост", host) : Field($"Выражение URL ({rule.MatchKind})", pattern),
                new StackPanel { IsVisible = rule.Pattern == null, Children = { Field("Путь", path) } },
                Field("Этап паузы", stage), status
            }
        };
        await Dialog("Брейкпоинт", form, "Сохранить", validate: () =>
        {
            try
            {
                var set = engine.Read();
                var index = set.Breakpoints.FindIndex(item => item.Id == rule.Id);
                if (current != null && index < 0) throw new InvalidOperationException("Правило удалено из списка брейкпоинтов.");
                var updated = new BreakpointRule
                {
                    Id = rule.Id, Name = name.Text?.Trim() ?? "", Method = (string)method.SelectedItem!,
                    Host = host.Text?.Trim() ?? "", Path = path.Text?.Trim() ?? "",
                    Pattern = rule.Pattern == null ? null : pattern.Text?.Trim() ?? "", MatchKind = rule.MatchKind,
                    Stage = stages[stage.SelectedIndex], Enabled = enabled.IsChecked == true
                };
                if (updated.Name.Length == 0) throw new ArgumentException("Укажите название.");
                if (index >= 0) set.Breakpoints[index] = updated;
                else set.Breakpoints.Add(updated);
                engine.Save(set);
                RefreshRuleLists(RuleTool.Breakpoints, rule.Id);
                return true;
            }
            catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); return false; }
        }, draft: current != null || entry == null ? ReadDraft : null);

        object ReadDraft() => (name.Text?.Trim(), method.SelectedItem, stage.SelectedIndex, enabled.IsChecked,
            rule.Pattern == null ? host.Text?.Trim() : pattern.Text?.Trim(), path.Text?.Trim());
    }

    private void RefreshPauses()
    {
        var pending = session.Rules.Pending;
        var ids = pending.Select(pause => pause.Id).ToHashSet();
        bool arrived = ids.Any(id => !knownPauses.Contains(id));
        knownPauses.Clear();
        knownPauses.UnionWith(ids);
        pauseIndicator.Content = $"Ⅱ На паузе · {pending.Count}";
        pauseIndicator.IsVisible = pending.Count > 0;
        if (pending.Count == 0) StopPauseBlink();
        else if (arrived)
        {
            pauseBlink.Stop();
            blinkTicks = 6;
            pauseIndicator.Classes.Add("pulse");
            pauseBlink.Start();
        }

        if (pauseList == null) return;
        var selected = (pauseList.SelectedItem as PauseRow)?.Pause.Id;
        var rows = pending.Select(pause => new PauseRow(pause)).ToArray();
        pauseList.ItemsSource = rows;
        pauseList.SelectedItem = rows.FirstOrDefault(row => row.Pause.Id == selected) ?? rows.FirstOrDefault();
        resumeAllPauses!.IsEnabled = rows.Length > 0;
        foreach (var (id, editor) in pauseEditors.ToArray())
            if (!ids.Contains(id)) editor.Close();
    }

    private void StopPauseBlink()
    {
        pauseBlink.Stop();
        pauseIndicator.Classes.Remove("pulse");
    }

    private void OpenPauseQueue(object? sender, RoutedEventArgs e)
    {
        if (pauseQueue != null)
        {
            pauseQueue.WindowState = WindowState.Normal;
            pauseQueue.Activate();
            return;
        }
        var queue = new Window
        {
            Title = "Очередь приостановленных обменов", Width = 760, Height = 380, MinWidth = 635, MinHeight = 245,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        pauseQueue = queue;
        var list = new ListBox();
        pauseList = list;
        void Open()
        {
            if (list.SelectedItem is not PauseRow row) return;
            if (pauseEditors.TryGetValue(row.Pause.Id, out var open)) { open.Activate(); return; }
            var editor = new BreakpointPauseEditor(row.Pause);
            pauseEditors.Add(row.Pause.Id, editor);
            editor.Closed += (_, _) => pauseEditors.Remove(row.Pause.Id);
            editor.Show(queue);
        }
        var resume = Button("Продолжить", () => (list.SelectedItem as PauseRow)?.Pause.Continue(), primary: true);
        var all = Button("Продолжить все", () => { foreach (var pause in session.Rules.Pending) pause.Continue(); });
        resumeAllPauses = all;
        var openExchange = Button("Открыть выбранный обмен", Open);
        resume.IsEnabled = openExchange.IsEnabled = false;
        list.SelectionChanged += (_, _) => resume.IsEnabled = openExchange.IsEnabled = list.SelectedItem is PauseRow;
        list.DoubleTapped += (_, _) => Open();
        var root = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 6 };
        Add(root, list, 0);
        Add(root, Row(resume, all, openExchange, Button("Правила брейкпоинтов", () =>
        {
            OpenRuleList(RuleTool.Breakpoints);
            queue.WindowState = WindowState.Minimized;
            Activate();
        })), 1);
        queue.Content = root;
        queue.Closed += (_, _) => { pauseList = null; pauseQueue = null; resumeAllPauses = null; };
        RefreshPauses();
        queue.Show(this);
    }
}
