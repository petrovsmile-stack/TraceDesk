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
    internal sealed class MapListPanel : DockPanel
    {
        internal DataGrid Table { get; } = new() { SelectionMode=DataGridSelectionMode.Single };
        private ObservableCollection<Rule> rows = [];

        internal void LoadRules(IEnumerable<Rule> rules)
        {
            rows = new(rules);
            Table.ItemsSource = rows;
        }

        internal void MapSaved(MapRule saved)
        {
            var previous=rows.FirstOrDefault(row=>row.Id==saved.Id);
            if (previous==null)
            {
                rows.Add(saved);
                if (Table.SelectedItem==null) Table.SelectedItem=saved;
                return;
            }
            bool selected=Table.SelectedItem==previous;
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

    public static MapRule? EditMap(Window owner, RuleEngine engine, Exchange? entry = null, MapRule? existing = null)
    {
        var rule = new MapRule { Pattern = entry?.Request.Url ?? "" };
        FillEndpoint(rule, entry);
        if (entry is not null && existing is null)
        {
            var exact = engine.Read().Maps.Where(candidate =>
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

        var root = Ui.Shell(owner, "Локальная подмена ответа", out var window, 890, 710);
        var form = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        Ui.Dock(root, form, Dock.Top);
        form.Children.Add(new TextBlock { FontSize = 19, FontWeight = FontWeights.SemiBold,
            Text = existing is null ? "Новая подмена" : "Редактирование подмены" });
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
        var currentRules = engine.Read();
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
        foreach (var field in new[] { fields.Method, fields.Url, status })
            field.TextChanged += (_, _) => Preview();
        body.TextChanged += (_, _) => { missingBody = false; Preview(); };
        if (!missingBody) Preview();

        var headers = new PairEditor();
        headers.Load(rule.Headers.Select(h => KeyValuePair.Create(h.Name, h.Value)));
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
            var transform = new JsonTransformWindow(window, body.Text, $"Тело локальной подмены · {fields.Name.Text}", allowApply: true);
            if (transform.ShowDialog() == true && transform.AppliedResult is string result) ReplaceBody(result);
        }));
        Ui.Dock(panel, bodyTools, Dock.Top);
        panel.Children.Add(body);
        var bodyTab = MainWindow.Tab("Тело ответа", panel);
        body.InstallBodySearch(bodyTab);
        tabs.Items.Add(bodyTab);
        tabs.Items.Add(MainWindow.Tab("Заголовки", headers));
        root.Children.Add(tabs);

        void Save()
        {
            try
            {
                fields.Apply();
                if (!int.TryParse(status.Text, out var code) || code is < 200 or > 599)
                { status.Focus(); throw new ArgumentException("Введите HTTP-статус от 200 до 599."); }
                if (missingBody) throw new InvalidOperationException("Введите полное тело ответа.");
                rule.Status = code;
                rule.Headers = headers.Values().Select(h => new Header(h.Key, h.Value)).ToList();
                if (body.Text.Length > 0 && rule.Headers.Any(h =>
                    h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && h.Value.Contains("json", StringComparison.OrdinalIgnoreCase)))
                {
                    using var document = JsonDocument.Parse(body.Text);
                }
                engine.SaveMap(rule, body.Text == original ? raw : Encoding.UTF8.GetBytes(body.Text));
                window.DialogResult = true;
            }
            catch (JsonException ex) { tabs.SelectedIndex = 0; ShowError(JsonError(ex)); body.Focus(); }
            catch (Exception ex) { ShowError(ex.Message); }
        }
        var cancel = Ui.Button(IconKind.Close, "Отмена", () => window.DialogResult = false);
        cancel.IsCancel = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(Ui.Primary(Ui.Button(IconKind.Save, "Сохранить", Save)));
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.S || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            Save();
        };
        return window.ShowDialog() == true ? rule : null;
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
    public static void EditScript(Window owner,RuleEngine engine,Exchange? entry=null,ScriptRule? existing=null)
    {
        var rule=existing??new ScriptRule();
        if(entry!=null){rule.Name=$"{entry.Request.Method} {new Uri(entry.Request.Url).AbsolutePath}";rule.Method=entry.Request.Method;rule.Pattern=entry.Request.Url;}
        var root=Ui.Shell(owner,"JavaScript · правило",out var w,780,660,wrapControl:true);
        var form=new StackPanel();Ui.Dock(root,form,Dock.Top);var fields=new Fields(form,rule);
        string[] modes = ["Exact","Mask","Regex"];
        string[] captions = ["Точный URL","Маска","Регулярное выражение"];
        var kind=Ui.Choices(captions,captions[Math.Max(0,Array.IndexOf(modes,rule.MatchKind))]);
        var pattern=Ui.Text(rule.Pattern);var row=new DockPanel();Ui.Dock(row,kind,Dock.Left);row.Children.Add(pattern);Ui.Field(form,"Сопоставление URL",row);
        form.Children.Add(new TextBlock{Text="Обработчик изменяет message.body, message.headers и поля текущего запроса или ответа.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,7,4,7)});
        var tabs=new TabControl();
        ICSharpCode.AvalonEdit.TextEditor Editor(string code)
        {
            var ed=new ICSharpCode.AvalonEdit.TextEditor{Text=code,ShowLineNumbers=true,
                SyntaxHighlighting=ICSharpCode.AvalonEdit.Highlighting.HighlightingManager.Instance.GetDefinition("JavaScript")};
            ed.SetResourceReference(ICSharpCode.AvalonEdit.TextEditor.WordWrapProperty,"DataWrapEnabled");
            ed.SetResourceReference(ICSharpCode.AvalonEdit.TextEditor.HorizontalScrollBarVisibilityProperty,"DataHorizontalScroll");
            ed.SetResourceReference(Control.FontFamilyProperty,"CodeFont");ed.SetResourceReference(Control.ForegroundProperty,"Ink");ed.SetResourceReference(Control.BackgroundProperty,"Surface");
            ICSharpCode.AvalonEdit.Search.SearchPanel.Install(ed);return ed;
        }
        var req=Editor(rule.RequestCode);var res=Editor(rule.ResponseCode);
        var console=Ui.Text("",true,true);
        void AppendLog(string id,string line){if(id==rule.Id)w.Dispatcher.InvokeAsync(()=>{if(console.Text.Length>64000)console.Clear();console.AppendText(line+Environment.NewLine);console.ScrollToEnd();});}
        engine.ScriptConsole+=AppendLog;w.Closed+=(_,_)=>engine.ScriptConsole-=AppendLog;
        tabs.Items.Add(MainWindow.Tab("Консоль",console));
        tabs.Items.Add(MainWindow.Tab("Обработчик запроса",req));tabs.Items.Add(MainWindow.Tab("Обработчик ответа",res));tabs.SelectedIndex=1;
        Ui.Dock(root,SaveButton(w,()=>
        {
            fields.Apply();rule.MatchKind=modes[kind.SelectedIndex];rule.Pattern=pattern.Text;rule.RequestCode=req.Text;rule.ResponseCode=res.Text;
            if(rule.Pattern.Length==0)throw new InvalidOperationException("Укажите условие URL.");
            var cfg=engine.Read();var i=cfg.Scripts.FindIndex(r=>r.Id==rule.Id);if(i==-1)cfg.Scripts.Add(rule);else cfg.Scripts[i]=rule;engine.Save(cfg);
        }),Dock.Bottom);root.Children.Add(tabs);w.ShowDialog();
    }
    public static void Manage(Window owner,RuleEngine engine,string title)
    {
        bool scripts=title=="Скрипты",maps=title=="Локальная подмена";
        var mapPanel=maps ? new MapListPanel() : null;
        DockPanel root=mapPanel ?? new DockPanel();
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
            if(scripts)EditScript(w,engine,existing:chosen as ScriptRule);
            else if(maps)
            {
                var saved = EditMap(w,engine,existing:chosen as MapRule);
                Reload(saved?.Id ?? chosen?.Id);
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
        table.MouseDoubleClick+=(_,e)=>{if(!HitsFlag(e))Edit(false);};root.Children.Add(table);Reload();((MainWindow)owner).OpenWorkspace(title,root);
    }
}

