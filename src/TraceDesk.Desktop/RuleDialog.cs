using System.Collections;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

internal static class RuleDialog
{
    internal sealed class ScriptListPanel : DockPanel
    {
        internal Action<string>? ReloadAfterSave { get; set; }
    }

    internal sealed class MapEditorPanel(string ruleId, long? exchangeId, TabItem? returnTab) : DockPanel
    {
        internal string RuleId { get; } = ruleId;
        internal long? ExchangeId { get; set; } = exchangeId;
        internal TabItem? ReturnTab { get; set; } = returnTab;
        internal Action Save { get; set; } = null!;
    }

    internal sealed class MapListPanel : DockPanel
    {
        internal DataGrid Table { get; } = new() { SelectionMode=DataGridSelectionMode.Single };
        private ObservableCollection<Rule> rows = [];

        internal void LoadRules(IEnumerable<Rule> rules)
        {
            rows = new(rules);
            Table.ItemsSource = rows;
        }

        internal void MapSaved(MapRule saved, bool select)
        {
            var previous=rows.FirstOrDefault(row=>row.Id==saved.Id);
            if (previous==null)
            {
                rows.Add(saved);
                if (select || Table.SelectedItem==null) Table.SelectedItem=saved;
                return;
            }
            bool selected=select || Table.SelectedItem==previous;
            rows[rows.IndexOf(previous)]=saved;
            if (selected) Table.SelectedItem=saved;
        }
    }
    private sealed class Fields
    {
        public readonly TextBox Name, Method, Host, Path;
        public readonly TextBox Url = Ui.Text();
        public ComboBox? UrlMode { get; }
        private static readonly string[] Modes = ["Exact", "Mask", "Regex"];
        public readonly CheckBox Enabled;
        private readonly Rule rule;
        public Fields(Panel container,Rule rule)
        {
            this.rule=rule;
            var heading=new DockPanel();
            Enabled=new CheckBox{Content="Включено",IsChecked=rule.Enabled,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
            Ui.Dock(heading,Enabled,Dock.Right);
            Name=Ui.Text(rule.Name);heading.Children.Add(Name);Ui.Field(container,"Название правила",heading);
            Method=Ui.Text(rule.Method);Host=Ui.Text();Path=Ui.Text();
            if (rule is MapRule map)
            {
                Url.Text = map.UrlExpression;
                string[] names = ["Точный URL", "Маска", "Регулярное выражение"];
                UrlMode = Ui.Choices(names, names[Math.Max(0, Array.IndexOf(Modes, map.Pattern == null ? "Regex" : map.MatchKind))]);
                Ui.Field(container, "URL", Url);
                var row = new WrapPanel();
                Method.Width = 80;
                row.Children.Add(new Label { Content = "Метод", Target = Method });
                row.Children.Add(Method);
                row.Children.Add(UrlMode);
                var hint = Ui.HelpText("");
                void Hint() => hint.Text = UrlMode.SelectedIndex switch {
                    1 => "Маска по всему URL: * — любое число символов, ? — один символ.",
                    2 => "Регулярное выражение по полному URL, включая параметры.",
                    _ => "Полный URL, включая параметры после знака вопроса." };
                UrlMode.SelectionChanged += (_, _) => Hint();
                Hint(); row.Children.Add(hint); container.Children.Add(row);
            }
            else if(rule is EndpointRule ep)
            {
                var target=new Grid();
                target.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(78)});
                target.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
                target.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.35,GridUnitType.Star)});
                Host.Text=ep.Host;Path.Text=ep.Path;
                var group=new[]{("Метод",Method),("Хост",Host),("Точный путь",Path)};
                for(var i=0;i<group.Length;i++){var col=new StackPanel();Ui.Field(col,group[i].Item1,group[i].Item2);Grid.SetColumn(col,i);target.Children.Add(col);}
                container.Children.Add(target);
            }
            else Ui.Field(container,"HTTP-метод или ANY",Method);
        }
        public void Apply()
        {
            rule.Name=Name.Text.Trim();rule.Method=Method.Text.Trim().ToUpperInvariant();rule.Enabled=Enabled.IsChecked==true;
            if(rule.Name.Length==0 || rule.Method.Length==0)throw new InvalidOperationException("Укажите название и метод.");
            if(rule is MapRule map) ApplyUrl(map);
            else if(rule is EndpointRule ep){ep.Host=Host.Text.Trim();ep.Path=Path.Text.Trim();}
        }
        public void ApplyUrl(MapRule map)
        {
            map.MatchKind = Modes[UrlMode!.SelectedIndex];
            if (map.Method == "*") map.Method = "ANY";
            var pattern = Url.Text.Trim();
            if (ReferenceEquals(rule, map) && map.Pattern == null && map.MatchKind == "Regex" && pattern == map.UrlExpression) return;
            map.Pattern = pattern;
        }
    }
    private static void FillEndpoint(EndpointRule target,Exchange? entry)
    {
        if(entry==null||!Uri.TryCreate(entry.Request.Url,UriKind.Absolute,out var url))return;
        target.Method=entry.Request.Method;target.Host=url.Authority;target.Path=url.AbsolutePath;
        target.Name=$"{target.Method} {target.Path}";
    }
    private static Button SaveButton(Window owner, Action write)
    {
        var button = Ui.Primary(Ui.Button(IconKind.Save, "Сохранить", () =>
        {
            try { write(); owner.DialogResult = true; }
            catch (Exception ex) { Ui.Error(owner, ex.Message); }
        }));
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.Margin = new Thickness(2, 8, 2, 2);
        return button;
    }

    public static void EditBreakpoint(Window owner,RuleEngine engine,Exchange? entry=null,BreakpointRule? existing=null)
    {
        var rule=existing??new BreakpointRule();if(existing==null)FillEndpoint(rule,entry);
        var root=Ui.Shell(owner,"Брейкпоинт",out var w,640,340);
        var form=new StackPanel();var fields=new Fields(form,rule);
        var labels=new[]{"Запрос","Ответ","Оба"};var values=new[]{"Request","Response","Both"};
        var stage=Ui.Choices(labels,labels[Math.Max(0,Array.IndexOf(values,rule.Stage))]);Ui.Field(form,"Этап паузы",stage);
        Ui.Dock(root,SaveButton(w,()=>
        {
            fields.Apply();rule.Stage=values[stage.SelectedIndex];var cfg=engine.Read();
            var i=cfg.Breakpoints.FindIndex(r=>r.Id==rule.Id);if(i==-1)cfg.Breakpoints.Add(rule);else cfg.Breakpoints[i]=rule;engine.Save(cfg);
        }),Dock.Bottom);root.Children.Add(form);w.ShowDialog();
    }

    public static void EditMap(MainWindow owner, RuleEngine engine, Exchange? entry = null, MapRule? existing = null)
    {
        var rule = new MapRule { Pattern = entry?.Request.Url ?? "" };
        FillEndpoint(rule, entry);
        var currentRules = engine.Read();
        if (existing is not null)
        {
            string id = existing.Id;
            existing = currentRules.Maps.FirstOrDefault(candidate => candidate.Id == id);
            if (existing is null)
            {
                Ui.Error(owner, "Правило удалено из списка подмен.");
                return;
            }
        }
        if (entry is not null && existing is null)
        {
            var exact = currentRules.Maps.Where(candidate =>
                (candidate.Method == "ANY" || string.Equals(candidate.Method, rule.Method, StringComparison.OrdinalIgnoreCase)) &&
                MatchesPreview(candidate,entry.Request.Url));
            existing = exact.FirstOrDefault(candidate => candidate.Enabled) ?? exact.FirstOrDefault();
        }
        if (existing is not null) rule = existing;
        else if (entry is not null)
        {
            rule.Status = entry.Response.Status;
            rule.Headers = [.. entry.Response.Headers];
        }

        var returnTab = owner.WorkTabs.SelectedItem as TabItem;
        bool IsOpenEditor(FrameworkElement panel)
        {
            if (panel is not MapEditorPanel editor ||
                !(editor.RuleId == rule.Id || (existing is null && entry is not null && editor.ExchangeId == entry.Id)))
                return false;
            if (!ReferenceEquals(returnTab?.Tag, editor)) editor.ReturnTab = returnTab;
            return true;
        }
        if (owner.ActivateWorkspace(IsOpenEditor)) return;

        var root = new MapEditorPanel(rule.Id, existing is null ? entry?.Id : null, returnTab)
        {
            Margin = new Thickness(12, 8, 12, 10)
        };
        bool initialEnabled = rule.Enabled;
        string? initialRule = existing is null ? null : JsonSerializer.Serialize(rule);
        var form = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        Ui.Dock(root, form, Dock.Top);
        var heading = new TextBlock { FontSize = 19, FontWeight = FontWeights.SemiBold,
            Text = existing is null ? "Новая подмена" : "Редактирование подмены" };
        form.Children.Add(heading);
        var fields = new Fields(form, rule);
        fields.Enabled.Content = "Правило включено";
        var status = Ui.Text(rule.Status.ToString());
        status.Width = 100; status.HorizontalAlignment = HorizontalAlignment.Left;
        Ui.Field(form, "HTTP-статус", status);
        var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        Ui.Dock(root, footer, Dock.Bottom);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        Ui.Dock(footer, buttons, Dock.Right);
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 12, 0) };
        footer.Children.Add(hint);
        void UpdateHint()
        {
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            hint.Text = !currentRules.MapsEnabled ? "Инструмент «Локальная подмена» выключен." : fields.Enabled.IsChecked == true
                ? "Подмена применится при следующем подходящем запросе."
                : "Правило будет сохранено выключенным.";
        }
        void ShowError(string message)
        {
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Error");
            hint.Text = message;
        }
        var raw = existing is null ? entry?.Response.Body ?? [] : [];
        bool missingBody = existing is null && entry?.ResponseTruncated == true;
        UpdateHint();
        if (missingBody) ShowError("Захвачено только начало ответа. Введите полное тело.");
        if (existing is not null)
        {
            try { raw = File.ReadAllBytes(rule.FilePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { missingBody = true; ShowError("Не удалось прочитать файл. " + ex.Message); }
        }
        bool hadMissingBody = missingBody;
        if (missingBody) raw = [];
        var original = Encoding.UTF8.GetString(raw);
        var body = new JsonTextView(editable: true, folding: true) { Text = original };
        void Preview()
        {
            UpdateHint();
            if (!currentRules.MapsEnabled || fields.Enabled.IsChecked != true) return;
            var draft = new MapRule { Id = rule.Id, Method = fields.Method.Text.Trim().ToUpperInvariant() };
            fields.ApplyUrl(draft);
            if (FindShadow(currentRules, draft) is { } conflict)
                ShowError($"Первым сработает правило «{conflict.Name}». Чтобы применить эту подмену, отключите его в списке.");
            else if (body.Text.Length > 0 && (status.Text.Trim() is "204" or "205" or "304" || draft.Method == "HEAD"))
                ShowError("При таком методе или статусе HTTP клиент получает только заголовки.");
        }
        fields.Enabled.Checked += (_, _) => Preview();
        fields.Enabled.Unchecked += (_, _) => Preview();
        fields.UrlMode!.SelectionChanged += (_, _) => Preview();
        foreach (var field in new[] { fields.Name, fields.Method, fields.Url, status })
            field.TextChanged += (_, _) => Preview();
        body.TextChanged += (_, _) => { missingBody = false; Preview(); };
        if (!missingBody) Preview();
        root.IsVisibleChanged += (_, _) =>
        {
            if (!root.IsVisible) return;
            currentRules = engine.Read();
            if (!missingBody) Preview();
        };

        var headers = new PairEditor();
        headers.Load(rule.Headers.Select(h => KeyValuePair.Create(h.Name, h.Value)));
        headers.Changed += () =>
        {
            if (!headers.Values().SequenceEqual(rule.Headers.Select(h => KeyValuePair.Create(h.Name, h.Value))))
                Preview();
        };
        var tabs = new TabControl();
        var panel = new DockPanel();
        var bodyTools = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        void ReplaceBody(string value)
        {
            if (value != body.Text) body.Document.Replace(0, body.Document.TextLength, value);
            body.Focus();
        }
        var format = Ui.Button(IconKind.Script, "Форматировать JSON", () =>
        {
            try { ReplaceBody(Ui.FormatJson(body.Text)); }
            catch (JsonException ex) { ShowError(JsonError(ex)); body.Focus(); }
        });
        bodyTools.Children.Add(format);
        bodyTools.Children.Add(Ui.Button(IconKind.Transform, "Преобразовать JSON", () =>
        {
            var transform = new JsonTransformWindow(owner, body.Text, $"Тело локальной подмены · {fields.Name.Text}", allowApply: true);
            if (transform.ShowDialog() == true && transform.AppliedResult is string result) ReplaceBody(result);
        }));
        Ui.Dock(panel, bodyTools, Dock.Top);
        panel.Children.Add(body);
        var bodyTab = MainWindow.Tab("Тело ответа", panel);
        body.InstallBodySearch(bodyTab);
        tabs.Items.Add(bodyTab);
        tabs.Items.Add(MainWindow.Tab("Заголовки", headers));
        root.Children.Add(tabs);

        var close = Ui.Button(IconKind.Close, "Отмена", () => owner.CloseWorkspace(root));
        void Save()
        {
            try
            {
                fields.Apply();
                if (!int.TryParse(status.Text, out var code) || code is < 200 or > 599)
                { status.Focus(); throw new ArgumentException("Введите HTTP-статус от 200 до 599."); }
                if (missingBody) throw new InvalidOperationException("Введите полное тело ответа.");
                if (initialRule is not null)
                {
                    var current = engine.Read().Maps.FirstOrDefault(candidate => candidate.Id == rule.Id)
                        ?? throw new InvalidOperationException("Правило удалено из списка подмен.");
                    bool currentEnabled = current.Enabled;
                    current.Enabled = initialEnabled;
                    if (JsonSerializer.Serialize(current) != initialRule ||
                        (!hadMissingBody && !File.ReadAllBytes(current.FilePath).AsSpan().SequenceEqual(raw)))
                        throw new InvalidOperationException("Правило изменилось после открытия. Откройте актуальную версию из списка подмен.");
                    if (rule.Enabled == initialEnabled) rule.Enabled = currentEnabled;
                }
                rule.Status = code;
                rule.Headers = headers.Values().Select(h => new Header(h.Key, h.Value)).ToList();
                if (body.Text.Length > 0 && rule.Headers.Any(h =>
                    h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && h.Value.Contains("json", StringComparison.OrdinalIgnoreCase)))
                {
                    using var document = JsonDocument.Parse(body.Text);
                }
                var savedText = body.Text;
                var savedBytes = savedText == original ? raw : Encoding.UTF8.GetBytes(savedText);
                engine.SaveMap(rule, savedBytes);
                raw = savedBytes;
                original = savedText;
                hadMissingBody = false;
                initialEnabled = rule.Enabled;
                initialRule = JsonSerializer.Serialize(rule);
                root.ExchangeId = null;
                currentRules = engine.Read();
                fields.Enabled.IsChecked = rule.Enabled;
                heading.Text = "Редактирование подмены";
                close.Content = "Закрыть";
                owner.MapSaved(currentRules.Maps.Single(candidate => candidate.Id == rule.Id), root);
                hint.SetResourceReference(TextBlock.ForegroundProperty, "SocketOutgoing");
                hint.Text = "Подмена сохранена.";
            }
            catch (JsonException ex) { tabs.SelectedIndex = 0; ShowError(JsonError(ex)); body.Focus(); }
            catch (Exception ex) { ShowError(ex.Message); }
        }
        buttons.Children.Add(close);
        buttons.Children.Add(Ui.Primary(Ui.Button(IconKind.Save, "Сохранить", Save)));
        root.Save = Save;
        root.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            owner.CloseWorkspace(root);
        };
        owner.OpenWorkspace(existing is null ? "Новая подмена" : $"Подмена · {rule.Name}", root, reuseTitle: false);
    }

    private static string JsonError(JsonException error) =>
        $"Ошибка JSON в строке {(error.LineNumber ?? 0) + 1}, позиция {(error.BytePositionInLine ?? 0) + 1}.";

    private static bool MatchesPreview(MapRule map, string url)
    {
        try { return map.MatchesUrl(url); }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return false; }
    }

    private static MapRule? FindShadow(RuleSet rules, MapRule rule)
    {
        foreach (var earlier in rules.Maps.TakeWhile(candidate => candidate.Id != rule.Id))
        {
            if (!earlier.Enabled) continue;
            if (earlier.Method != "ANY" && !earlier.Method.Equals(rule.Method, StringComparison.OrdinalIgnoreCase)) continue;
            if (earlier.UrlExpression == rule.Pattern && (earlier.Pattern == null ? "Regex" : earlier.MatchKind) == rule.MatchKind) return earlier;
            if (rule.MatchKind == "Exact" && MatchesPreview(earlier, rule.Pattern!)) return earlier;
        }
        return null;
    }
    public static void EditScript(MainWindow owner, RuleEngine engine, Exchange? entry = null, ScriptRule? existing = null)
    {
        var rule = existing ?? new ScriptRule();
        if (owner.ActivateWorkspace(panel => panel is ScriptRuleEditor editor && editor.RuleId == rule.Id)) return;
        if (existing == null && entry != null && Uri.TryCreate(entry.Request.Url, UriKind.Absolute, out var url))
        {
            rule.Name = $"{entry.Request.Method} {url.AbsolutePath}";
            rule.Method = entry.Request.Method;
            rule.Pattern = entry.Request.Url;
        }
        var editor = new ScriptRuleEditor(owner, engine, rule, existing != null);
        owner.OpenWorkspace(existing != null ? $"Скрипт · {rule.Name}" : "Новый скрипт", editor, reuseTitle: false);
    }
    public static void Manage(MainWindow owner, RuleEngine engine, string title)
    {
        bool scripts=title=="Скрипты",maps=title=="Локальная подмена";
        if (scripts && owner.ActivateWorkspace(panel => panel is ScriptListPanel)) return;
        var scriptPanel = scripts ? new ScriptListPanel() : null;
        var mapPanel=maps ? new MapListPanel() : null;
        DockPanel root = (DockPanel?)scriptPanel ?? mapPanel ?? new DockPanel();
        root.Margin=new Thickness(12); var w=owner;
        var toolSwitch = new CheckBox { Content = scripts ? "Выполнять скрипты" : maps ? "Включить локальную подмену" : "Включить брейкпоинты",
            Margin = new Thickness(3, 2, 3, 8) };
        Ui.Dock(root, toolSwitch, Dock.Top);
        var toolbar=new WrapPanel();Ui.Dock(root,toolbar,Dock.Top);
        var table=mapPanel?.Table ?? new DataGrid{SelectionMode=DataGridSelectionMode.Single};
        void Column(string caption,string path,double width)=>table.Columns.Add(new DataGridTextColumn{Header=caption,Binding=new Binding(path),Width=width});
        table.Columns.Add(new DataGridTemplateColumn { Header="Вкл.", SortMemberPath=nameof(Rule.Enabled), Width=50,
            CellTemplate=(DataTemplate)owner.FindResource("RuleEnabledCell"), ClipboardContentBinding=new Binding(nameof(Rule.Enabled)) });
        Column("Название","Name",195);Column("Метод","Method",76);
        if(scripts){Column("Условие","MatchKind",80);Column("URL","Pattern",360);}
        else if (maps) { Column("URL","UrlExpression",360); Column("Статус","Status",80); }
        else {Column("Хост","Host",130);Column("Путь","Path",190);Column("Этап","Stage",80);}
        List<Rule> Items(RuleSet cfg)=>scripts?cfg.Scripts.Cast<Rule>().ToList():maps?cfg.Maps.Cast<Rule>().ToList():cfg.Breakpoints.Cast<Rule>().ToList();
        void Reload(string? id=null)
        {
            var cfg=engine.Read();
            toolSwitch.IsChecked = scripts ? cfg.ScriptsEnabled : maps ? cfg.MapsEnabled : cfg.BreakpointsEnabled;
            var all=Items(cfg);
            if (mapPanel!=null) mapPanel.LoadRules(all);
            else table.ItemsSource=all;
            table.SelectedItem=all.FirstOrDefault(x=>x.Id==id)??all.FirstOrDefault();
        }
        if (scriptPanel != null) scriptPanel.ReloadAfterSave = id => Reload(id);
        void Mutate(Action<RuleSet> change,string? focus=null)
        {
            try{var cfg=engine.Read();change(cfg);engine.Save(cfg);}catch(Exception ex){Ui.Error(w,ex.Message);}
            Reload(focus);
        }
        toolSwitch.Click += (_, _) =>
        {
            bool enabled = toolSwitch.IsChecked == true;
            var selected = (table.SelectedItem as Rule)?.Id;
            Mutate(cfg =>
            {
                if (scripts) cfg.ScriptsEnabled = enabled;
                else if (maps) cfg.MapsEnabled = enabled;
                else cfg.BreakpointsEnabled = enabled;
            }, selected);
        };
        void SetEnabled(Rule row, bool enabled)
        {
            var cfg = engine.Read();
            Items(cfg).Single(rule => rule.Id == row.Id).Enabled = enabled;
            engine.Save(cfg);
            row.Enabled = enabled;
        }
        void FlagChanged(object sender, RoutedEventArgs args)
        {
            if (args.OriginalSource is not CheckBox { DataContext: Rule row, IsChecked: bool enabled } box || row.Enabled == enabled) return;
            try
            {
                SetEnabled(row, enabled);
                table.SelectedItem = row;
            }
            catch (Exception ex)
            {
                box.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateTarget();
                Ui.Error(w, ex.Message);
            }
        }
        table.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(FlagChanged));
        table.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(FlagChanged));
        static bool HitsFlag(MouseEventArgs e) =>
            e.OriginalSource is CheckBox or FrameworkElement { TemplatedParent: CheckBox };
        void Edit(bool create)
        {
            var chosen=create?null:table.SelectedItem as Rule;
            if(!create && chosen==null)return;
            if (scripts)
            {
                EditScript(owner, engine, existing: chosen as ScriptRule);
                return;
            }
            else if(maps)
            {
                EditMap(owner, engine, existing: chosen as MapRule);
                return;
            }
            else EditBreakpoint(w,engine,existing:chosen as BreakpointRule);
            Reload(chosen?.Id);
        }
        toolbar.Children.Add(Ui.Button(IconKind.Add, "Создать",()=>Edit(true)));
        toolbar.Children.Add(Ui.Button(IconKind.Edit, "Изменить",()=>Edit(false)));
        toolbar.Children.Add(Ui.Button("Вкл. / выкл.",()=>{if(table.SelectedItem is Rule r)Mutate(cfg=>Items(cfg).Single(x=>x.Id==r.Id).Enabled=!r.Enabled,r.Id);}));
        toolbar.Children.Add(Ui.Button(IconKind.Clear, "Удалить",()=>{if(table.SelectedItem is Rule r)Mutate(cfg=>{if(scripts)cfg.Scripts.RemoveAll(x=>x.Id==r.Id);else if(maps)cfg.Maps.RemoveAll(x=>x.Id==r.Id);else cfg.Breakpoints.RemoveAll(x=>x.Id==r.Id);});}));
        if(scripts)
        {
            toolbar.Children.Add(Ui.Button(IconKind.Copy, "Дублировать",()=>
            {
                if(table.SelectedItem is ScriptRule r)Mutate(cfg=>{var copy=cfg.Scripts.First(x=>x.Id==r.Id);var clone=JsonSerializer.Deserialize<ScriptRule>(JsonSerializer.Serialize(copy))!;clone.Id=Guid.NewGuid().ToString("N");clone.Name+=" (копия)";cfg.Scripts.Add(clone);});
            }));
            var options=new WrapPanel{Margin=new Thickness(3,6,3,6)};
            options.Children.Add(Ui.Button("Тестовые хосты…",()=>
            {
                var hosts=Ui.Ask(w,"Тестовые хосты · по одному имени на строку",string.Join(Environment.NewLine,engine.Read().ScriptHosts),true);
                if(hosts!=null)Mutate(cfg=>cfg.ScriptHosts=hosts.Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            }));
            Ui.Dock(root,options,Dock.Top);table.AllowDrop=true;
            Point start=default; ScriptRule? dragged=null;
            table.PreviewMouseLeftButtonDown+=(_,e)=>{start=e.GetPosition(table);dragged=HitsFlag(e)?null:(ItemsControl.ContainerFromElement(table,e.OriginalSource as DependencyObject) as DataGridRow)?.Item as ScriptRule;};
            table.PreviewMouseMove+=(_,e)=>
            {
                if(e.LeftButton!=MouseButtonState.Pressed||dragged==null||(e.GetPosition(table)-start).Length<8)return;
                var id=dragged.Id;dragged=null;DragDrop.DoDragDrop(table,new DataObject("TraceDesk.ScriptId",id),DragDropEffects.Move);
            };
            table.Drop+=(_,e)=>
            {
                var target=(ItemsControl.ContainerFromElement(table,e.OriginalSource as DependencyObject) as DataGridRow)?.Item as ScriptRule;
                if(e.Data.GetData("TraceDesk.ScriptId") is not string id||id==target?.Id)return;
                Mutate(cfg=>{var from=cfg.Scripts.FindIndex(r=>r.Id==id);if(from<0)return;var to=target==null?cfg.Scripts.Count-1:cfg.Scripts.FindIndex(r=>r.Id==target.Id);var moved=cfg.Scripts[from];cfg.Scripts.RemoveAt(from);cfg.Scripts.Insert(Math.Clamp(to,0,cfg.Scripts.Count),moved);},id);
            };
        }
        table.MouseDoubleClick+=(_,e)=>{if(!HitsFlag(e))Edit(false);};root.Children.Add(table);Reload();owner.OpenWorkspace(title,root);
    }
}

