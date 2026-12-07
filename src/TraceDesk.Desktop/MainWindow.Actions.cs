using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private void CommandBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateProxyButtonLabel(e.NewSize.Width);
        IconGlyph.SetIconOnly(JournalFiltersButton, e.NewSize.Width < 560);
        FilterTagStrip.MaxWidth = Math.Clamp(e.NewSize.Width * 0.30, 90, 480);
    }

    private static T? Ancestor<T>(DependencyObject? item) where T:DependencyObject
    {
        while(item!=null && item is not T)
            item = item is FrameworkContentElement content ? content.Parent : VisualTreeHelper.GetParent(item);
        return item as T;
    }

    private static string? JournalCellText(Exchange row, DataGridColumn? column) =>
        column?.OnCopyingCellClipboardContent(row) switch
        {
            DateTimeOffset time => time.ToString("HH:mm:ss.fff"),
            bool usesTls => usesTls ? "Соединение с TLS" : "Без TLS",
            var value => value?.ToString()
        };

    private void CanCopyJournalCell(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Copy) return;
        var cell = Journal.CurrentCell;
        e.CanExecute = cell.IsValid && cell.Item is Exchange && Journal.SelectedItems.Contains(cell.Item);
        e.Handled = true;
    }

    private void CopyJournalCell(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Copy) return;
        var cell = Journal.CurrentCell;
        if (cell.IsValid && cell.Item is Exchange row && Journal.SelectedItems.Contains(row))
            Copy(JournalCellText(row, cell.Column));
        e.Handled = true;
    }

    private void JournalRightClick(object s,MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Right) return;
        var d=e.OriginalSource as DependencyObject;
        if (Ancestor<System.Windows.Controls.Primitives.DataGridColumnHeader>(d) is not null)
        {
            e.Handled = true;
            var menu = new ContextMenu();
            AddMenu(menu, IconKind.Columns, "Настроить столбцы…", () => EditJournalColumns(this,new RoutedEventArgs()));
            menu.PlacementTarget = Journal;
            menu.IsOpen = true;
            return;
        }
        var cell=Ancestor<DataGridCell>(d);
        if(Ancestor<DataGridRow>(d)?.Item is not Exchange x)return;
        if (!Journal.SelectedItems.Contains(x)) Journal.SelectedItem=x;
        else if (Journal.SelectedItems.Count > 1) e.Handled = true;
        cellValue = JournalCellText(x, cell?.Column);
    }
    private static MenuItem AddMenu(ItemsControl parent,string label,Action action)
    {
        var item=new MenuItem{Header=label};item.Click+=(_,_)=>action();parent.Items.Add(item);return item;
    }
    private static MenuItem AddMenu(ItemsControl parent, IconKind icon, string label, Action action)
    {
        var item = AddMenu(parent, label, action);
        IconGlyph.SetKind(item, icon);
        return item;
    }
    private void JournalMenuOpening(object s,ContextMenuEventArgs e)
    {
        var source = e?.OriginalSource as DependencyObject;
        if(Ancestor<System.Windows.Controls.Primitives.DataGridColumnHeader>(source)!=null || Selected == null){if(e!=null)e.Handled=true;return;}
        var m=Journal.ContextMenu; m.Items.Clear();
        if (Journal.SelectedItems.Count > 1)
        {
            var rows = SelectedJournalRows();
            if (rows.Length==2)
                AddMenu(m, IconKind.Compare, "Сравнить запросы", () => ShowComparison(rows[0], rows[1])).InputGestureText = compareShortcut;
            AddMenu(m, IconKind.Copy, "Копировать URL выбранных запросов", () => Copy(string.Join(Environment.NewLine,rows.Select(row=>row.Request.Url))));
            AddMenu(m, IconKind.Export, "Экспортировать выбранные запросы в HAR", () => Export(rows));
            AddMenu(m, IconKind.Clear, "Удалить из журнала", () => RemoveJournalRows(rows)).InputGestureText = deleteShortcut;
            return;
        }
        var x = Ancestor<DataGridRow>(source)?.Item as Exchange ?? Selected!;
        AddMenu(m, IconKind.Edit, "Алиас метода…", () => OpenJournalAlias(x)).InputGestureText = editAliasShortcut;
        AddMenu(m,IconKind.Copy, "Копировать URL",()=>Copy(x.Request.Url));
        AddMenu(m,IconKind.Copy, "Копировать значение ячейки",()=>Copy(cellValue));
        void SetTint(string key)
        {
            if (key.Length == 0) endpointColors.Remove(x.EndpointKey);
            else endpointColors[x.EndpointKey] = key;
            foreach (var row in entries.Where(row => row.EndpointKey == x.EndpointKey)) row.EndpointColor = key;
            SavePreferences();
            Journal.Items.Refresh();
        }
        var tint = new MenuItem { Header = "Цвет алиаса, URL и пути", Icon = new IconGlyph { Kind = IconKind.Palette } };
        m.Items.Add(tint);
        foreach (var color in ThemeManager.EndpointTints)
        {
            var swatch = ColorSwatch();
            swatch.SetResourceReference(Border.BackgroundProperty, color.Key);
            AddMenu(tint, color.Label, () => SetTint(color.Key)).Icon = swatch;
        }
        tint.Items.Add(new Separator());
        AddMenu(tint, IconKind.Restore, "Сбросить", () => SetTint(""));
        AddComparisonMenu(m,x);
        var canReplay = CanEditAndReplay(x);
        void CopyCurl(bool auth, Func<Exchange, bool, string> format)=>Run(()=>
        {
            if(x.RequestTruncated){Ui.Error(this,"Тело усечено. Для команды cURL потребуется полное тело.");return;}
            Copy(format(x,auth));
        });
        var sensitive=x.Request.Headers.Any(h=>h.Name.Equals("Cookie",StringComparison.OrdinalIgnoreCase)||h.Name.Equals("Authorization",StringComparison.OrdinalIgnoreCase));
        var curl=new MenuItem{Icon=new IconGlyph { Kind=IconKind.Script }, Header="Копировать как cURL",IsEnabled=canReplay};m.Items.Add(curl);
        var ca=new MenuItem{Header="Сохранить исходные Authorization и Cookie",IsCheckable=true,StaysOpenOnClick=true,IsEnabled=sensitive};curl.Items.Add(ca);
        AddMenu(curl,IconKind.Copy, "Скопировать команду PowerShell",()=>CopyCurl(ca.IsChecked, CaptureTools.Curl));
        AddMenu(curl,IconKind.Copy, "Скопировать команду Bash",()=>CopyCurl(ca.IsChecked, CaptureTools.CurlBash));
        m.Items.Add(new Separator());
        var repeat=new MenuItem{Icon=new IconGlyph { Kind=IconKind.Restore }, Header="Повторить",IsEnabled=canReplay};m.Items.Add(repeat);
        var ra=new MenuItem{Header="Сохранить исходные Authorization и Cookie",IsCheckable=true,StaysOpenOnClick=true,IsEnabled=sensitive};repeat.Items.Add(ra);
        AddMenu(repeat,IconKind.Send, "Отправить",async ()=>await Guard(async()=>
        {
            if(x.RequestTruncated) {new ExchangeEditor(this,session,OpenEntry,x).Show();return;}
            if(!session.Running)throw new InvalidOperationException("Сначала включите захват.");
            OpenEntry(await session.SendAsync(CaptureTools.Replay(x,ra.IsChecked),x.Id));
        }));
        var editReplay = AddMenu(m, IconKind.Edit, "Изменить и повторить", () => EditAndReplay(x));
        editReplay.IsEnabled = canReplay;
        editReplay.InputGestureText = editReplayShortcut;
        var tools=new MenuItem{Icon=new IconGlyph { Kind=IconKind.Tools }, Header="Инструменты",IsEnabled=canReplay};m.Items.Add(tools);
        AddMenu(tools,IconKind.Pause, "Создать брейкпоинт",()=>RuleDialog.EditBreakpoint(this,session.Rules,x));
        AddMenu(tools,IconKind.Map, "Создать локальную подмену",()=>EditLocalMap(x));
        AddMenu(tools,IconKind.Script, "Создать скрипт",()=>RuleDialog.EditScript(this,session.Rules,x));
        m.Items.Add(new Separator());
        AddMenu(m,IconKind.Pin,x.Pinned?"Открепить запрос":"Закрепить запрос",()=>Run(()=>
        {
            session.Annotate(x,!x.Pinned,x.Comment,x.Color);
            if(view.SortDescriptions.Count==0 || view.SortDescriptions[0].PropertyName!="Pinned")
                view.SortDescriptions.Insert(0,new System.ComponentModel.SortDescription("Pinned",System.ComponentModel.ListSortDirection.Descending));
            view.Refresh();Journal.SelectedItem=x;
        }));
        AddMenu(m, IconKind.Comment, "Добавить комментарий", () => EditJournalComment(x)).InputGestureText = commentShortcut;
        var colors=new MenuItem{Header="Выделить цветом",Icon=new IconGlyph { Kind=IconKind.Palette }};m.Items.Add(colors);
        foreach(var (label,value) in new[]{("Янтарный","#FFF0BE"),("Мятный","#CEF2E6"),("Голубой","#D8EBFC"),("Снять выделение","")})
        {
            var item = AddMenu(colors,label,()=>Run(()=>{session.Annotate(x,x.Pinned,x.Comment,value);RefreshEntries();view.Refresh();Journal.Items.Refresh();}));
            if (value.Length == 0) IconGlyph.SetKind(item, IconKind.Restore);
            else item.Icon = ColorSwatch((Brush)new BrushConverter().ConvertFromString(value)!);
        }
        AddMenu(m,IconKind.Export, "Экспортировать запрос в HAR",()=>Export([x]));
        if(Uri.TryCreate(x.Request.Url,UriKind.Absolute,out var uri)&&uri.Scheme=="https")
            AddMenu(m,IconKind.Lock, "Включить просмотр HTTPS для хоста",()=>Run(()=>session.SetInspectHost(uri.Host,true)));
        AddMenu(m, IconKind.Clear, "Удалить записи до этого запроса…", () => ShowJournalCleanup(x));
        AddMenu(m,IconKind.Clear, "Удалить из журнала",()=>RemoveJournalRows([x])).InputGestureText = deleteShortcut;
    }

    private static bool CanEditAndReplay(Exchange entry) => !entry.IsTunnel && entry.Socket == null && entry.Request.Method != "WSS";

    private void EditAndReplay(Exchange entry) => new ExchangeEditor(this, session, OpenEntry, entry).Show();

    private void OpenJournalAlias(Exchange entry) => Run(() => EditAlias(entry));

    private void EditJournalComment(Exchange entry) => Run(() =>
    {
        if (Ui.Ask(this, "Комментарий", entry.Comment, true) is not string value) return;
        session.Annotate(entry, entry.Pinned, value, entry.Color);
        RefreshEntries();
        view.Refresh();
    });

    private Exchange[] SelectedJournalRows()
    {
        var selected = Journal.SelectedItems.OfType<Exchange>().ToHashSet();
        return selected.Count <= 1 ? [.. selected] : Journal.Items.OfType<Exchange>().Where(selected.Contains).ToArray();
    }

    private void RemoveJournalRows(IEnumerable<Exchange> rows) => Run(() =>
    {
        session.Remove(rows.Select(row => row.Id));
        RefreshEntries();
    });
    private void NewRequest(object s,RoutedEventArgs e)=>new ExchangeEditor(this,session,OpenEntry).Show();
    private void ManageBreaks(object s,RoutedEventArgs e)=>RuleDialog.Manage(this,session.Rules,"Брейкпоинты");
    private void ManageMaps(object s,RoutedEventArgs e)=>RuleDialog.Manage(this,session.Rules,"Локальная подмена");
    private void ManageScripts(object s,RoutedEventArgs e)=>RuleDialog.Manage(this,session.Rules,"Скрипты");
    private void HttpsHosts(object s,RoutedEventArgs e)=>Run(()=>
    {
        var value=Ui.Ask(this,"HTTPS-хосты",string.Join(Environment.NewLine,session.InspectHosts.Order()),true,
            help: "Добавьте хост, чтобы видеть заголовки и тела HTTPS-запросов и ответов. Для остальных HTTPS-хостов в журнале видно только соединение CONNECT.\n\n" +
                  "Укажите точное имя или IP-адрес на каждой строке, например api.example.test. Для просмотра установите сертификат TraceDesk в «Настройки → Общие» и убедитесь, что хост разрешён в «Хосты для журнала».");
        if(value==null)return;
        var hosts=value.Split(new[]{'\n','\r'},StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Select(x=>x.ToLowerInvariant()).Distinct().ToList();
        if(hosts.Any(h=>Uri.CheckHostName(h)==UriHostNameType.Unknown))throw new ArgumentException("Введите точные имена хостов или IP-адреса.");
        foreach(var old in session.InspectHosts.ToArray())if(!hosts.Contains(old))session.SetInspectHost(old,false);
        foreach(var h in hosts)session.SetInspectHost(h,true);
    });
    private static Border ColorSwatch(Brush? brush = null) => new() { Width=12, Height=12, CornerRadius=new CornerRadius(3), Background=brush };

    private void SetupThemeMenu()
    {
        foreach (var theme in ThemeManager.Themes)
        {
            var option = AddMenu(ThemeMenu, theme.Name, () =>
            {
                Run(() => ThemeManager.Select(theme.Id, directory));
                UpdateChecks();
            });
            option.Tag = theme.Id;
            var swatch = ColorSwatch(ThemeManager.Swatch(theme.Id, theme.PreviewBrush));
            swatch.BorderThickness = new Thickness(1);
            swatch.SetResourceReference(Border.BorderBrushProperty, "InputLine");
            option.Icon = swatch;
            option.IsCheckable = true;
        }
        void UpdateChecks()
        {
            foreach (MenuItem item in ThemeMenu.Items) item.IsChecked = Equals(item.Tag, ThemeManager.CurrentId);
        }
        UpdateChecks();
        ThemeMenu.SubmenuOpened += (_, _) => UpdateChecks();
    }
    private void OpenShortcutSettings(object s,RoutedEventArgs e)
    {
        var root = Ui.Shell(this, "Горячие клавиши", out var dialog, 510, 450);
        root.Children.Add(ShortcutSettings());
        dialog.ShowDialog();
    }
    private void ProxySettings(object s,RoutedEventArgs e)
    {
        var root = Ui.Shell(this, "Общие настройки", out var w, 550, 565);
        var p = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var portBox = Ui.Text(port.ToString());
        portBox.Name = "ListenerPort";
        System.Windows.Automation.AutomationProperties.SetName(portBox, "Порт прослушивания");
        var portRow = new DockPanel();
        var portHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        portHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        string PortHint() => session.Running
            ? $"Сейчас слушает 127.0.0.1:{session.Port}. При следующем запуске захвата — 127.0.0.1:{port}."
            : $"Адрес при запуске захвата: 127.0.0.1:{port}.";
        portHint.Text = PortHint();
        var savePort = Ui.Button(IconKind.Save, "Сохранить порт", () => Run(() =>
        {
            if (!int.TryParse(portBox.Text.Trim(), out int value) || value is < 1 or > 65535)
            {
                portHint.SetResourceReference(TextBlock.ForegroundProperty, "Error");
                portHint.Text = "Введите целое число от 1 до 65535.";
                portBox.Focus();
                portBox.SelectAll();
                return;
            }
            string path = Path.Combine(directory, "listener-port.txt");
            File.WriteAllText(path + ".tmp", value.ToString());
            File.Move(path + ".tmp", path, true);
            port = value;
            portHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            portHint.Text = "Порт сохранён. " + PortHint();
            UpdateCapture();
        }));
        Ui.Dock(portRow, savePort, Dock.Right);
        portRow.Children.Add(portBox);
        Ui.Field(p, "Порт прослушивания", portRow);
        p.Children.Add(portHint);
        var rowLimit = Ui.Text(session.JournalLimits.Requests.ToString());
        var sizeLimit = Ui.Text(session.JournalLimits.Megabytes.ToString());
        rowLimit.Name = "JournalRequestLimit";
        sizeLimit.Name = "JournalSizeLimit";
        var limits = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        var countField = new StackPanel();
        var sizeField = new StackPanel();
        Ui.Field(countField,"Максимум запросов",rowLimit);
        Ui.Field(sizeField,"Размер журнала, МБ",sizeLimit);
        limits.Children.Add(countField);
        limits.Children.Add(sizeField);
        Ui.Field(p,"Журнал на диске",limits);
        var hint = Ui.HelpText("При достижении любого лимита удаляются самые старые записи. Закреплённые удаляются в последнюю очередь.");
        p.Children.Add(hint);
        p.Children.Add(Ui.Button(IconKind.Save,"Сохранить лимиты журнала",()=>Run(()=>
        {
            if (!int.TryParse(rowLimit.Text,out int count) || count<1 || !int.TryParse(sizeLimit.Text,out int mb) || mb<1)
            {
                hint.Text="Введите положительные целые числа в обоих полях.";
                return;
            }
            session.ConfigureJournal(new JournalLimits(count,mb));
            RefreshEntries();
            UpdateJournalSize();
            hint.Text="Лимиты применены. Файл журнала: " + session.JournalPath;
        })));
        var location = Ui.Text(resources.Next ?? resources.Active, readOnly: true);
        var storage = new DockPanel();
        Ui.Dock(storage, Ui.Button(IconKind.Folder, "Выбрать папку…", () => Run(() =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Папка для ресурсов TraceDesk" };
            if (picker.ShowDialog(w) != true) return;
            resources.Select(picker.FolderName);
            location.Text = resources.Next ?? resources.Active;
        })), Dock.Right);
        storage.Children.Add(location);
        Ui.Field(p, "Папка ресурсов", storage);
        p.Children.Add(Ui.HelpText("После перезапуска TraceDesk скопирует правила, тела подмен, скрипты, алиасы и фильтры в подпапку TraceDesk.resources. Если в ней уже есть ресурсы TraceDesk, откроется этот набор."));
        Ui.Field(p,"Системный прокси Windows",Ui.Button(IconKind.Connect, "Включить для текущего пользователя",()=>Run(()=>
        {
            if(!session.Running)throw new InvalidOperationException("Сначала запустите захват.");
            session.SystemProxy.Enable(session.Port);UpdateCapture();
        })));
        p.Children.Add(Ui.Button(IconKind.Restore, "Восстановить настройки",()=>Run(()=>{
            session.SystemProxy.Restore();UpdateCapture();
        })));
        Ui.Field(p,"Сертификат для просмотра HTTPS",Ui.Button(IconKind.Lock, "Установить сертификат в хранилище пользователя",()=>Run(()=>{session.Certificates.InstallTrust();})));
        p.Children.Add(Ui.Button(IconKind.Lock, "Удалить доверие к сертификату",()=>Run(()=>{session.Certificates.RemoveTrust();})));
        w.ShowDialog();
    }
    private sealed record PauseItem(PendingPause Pause)
    {
        public override string ToString()=>$"{Pause.Stage}   {Pause.Request.Method}   {Pause.Request.Url}   ·   {Pause.RuleName}";
    }
    public static readonly DependencyProperty PendingPauseCountProperty = DependencyProperty.Register(
        nameof(PendingPauseCount), typeof(int), typeof(MainWindow), new PropertyMetadata(0));
    public int PendingPauseCount => (int)GetValue(PendingPauseCountProperty);
    private HashSet<Guid> shownPauses = [];

    private void UpdateQueueIndicator(PendingPause[] pending)
    {
        var ids = pending.Select(pause => pause.Id).ToHashSet();
        bool arrived = ids.Any(id => !shownPauses.Contains(id));
        shownPauses = ids;
        SetValue(PendingPauseCountProperty, pending.Length);
        QueueButton.Content = $"На паузе · {pending.Length}";
        if (pending.Length == 0)
            QueueButton.BeginAnimation(OpacityProperty, null);
        else if (arrived)
        {
            var blink = new DoubleAnimation(1, 0.45, TimeSpan.FromMilliseconds(230))
            {
                AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.Stop
            };
            QueueButton.BeginAnimation(OpacityProperty, blink);
        }
    }

    private void UpdateQueue()
    {
        var pending=session.Rules.Pending.ToArray();
        UpdateQueueIndicator(pending);
        if(queueList==null)return;
        var selected=(queueList.SelectedItem as PauseItem)?.Pause.Id;
        queueList.ItemsSource=pending.Select(x=>new PauseItem(x)).ToList();
        queueList.SelectedItem=queueList.Items.Cast<PauseItem>().FirstOrDefault(x=>x.Pause.Id==selected)??queueList.Items.Cast<PauseItem>().FirstOrDefault();
    }
    private void OpenQueue(object s,RoutedEventArgs e)
    {
        if(queueWindow!=null)
        {
            if (queueWindow.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(queueWindow);
            queueWindow.Activate();
            return;
        }
        var root=Ui.Shell(this,"Очередь приостановленных обменов",out var w,720,380);queueWindow=w;
        var list=new ListBox();queueList=list;
        void Edit(){if(list.SelectedItem is PauseItem item)new ExchangeEditor(w,session,OpenEntry,pause:item.Pause).Show();}
        var actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var resume = Ui.Primary(Ui.Button(IconKind.Play, "Продолжить", () =>
        {
            if (list.SelectedItem is PauseItem item) item.Pause.Continue();
        }));
        var resumeAll = Ui.Button(IconKind.Play, "Продолжить все", () =>
        {
            foreach (var pause in session.Rules.Pending) pause.Continue();
        });
        var edit = Ui.Button(IconKind.Edit, "Открыть выбранный обмен", Edit);
        resume.IsEnabled = edit.IsEnabled = false;
        list.SelectionChanged += (_, _) => resume.IsEnabled = edit.IsEnabled = list.SelectedItem is PauseItem;
        resumeAll.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(ListBox.HasItems)) { Source = list });
        actions.Children.Add(resume);
        actions.Children.Add(resumeAll);
        actions.Children.Add(edit);
        actions.Children.Add(Ui.Button(IconKind.Settings, "Правила брейкпоинтов", () =>
        {
            ManageBreaks(this, new RoutedEventArgs());
            w.WindowState = WindowState.Minimized;
            Activate();
        }));
        Ui.Dock(root, actions, Dock.Bottom);
        list.MouseDoubleClick+=(_,_)=>Edit();root.Children.Add(list);
        w.Closed+=(_,_)=>{queueList=null;queueWindow=null;};UpdateQueue();w.Show();
    }
}

