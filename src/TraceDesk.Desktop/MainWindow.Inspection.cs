using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Microsoft.Win32;
using TraceDesk.Core;

namespace TraceDesk.Desktop;
public partial class MainWindow
{
    internal void OpenWorkspace(string title, FrameworkElement content, bool activate = true, bool reuseTitle = true)
    {
        var tab = reuseTitle ? WorkTabs.Items.OfType<TabItem>().FirstOrDefault(t => Equals(t.ToolTip, title)) : null;
        if(tab==null)
        {
            tab=new TabItem{ToolTip=title}; var header=new StackPanel{Orientation=Orientation.Horizontal};
            header.Children.Add(new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center});
            var close=Ui.Button("×",()=>CloseWorkspaceTab(tab));
            close.MinHeight=18;close.Padding=new Thickness(4,0,4,0);header.Children.Add(close);tab.Header=header;
            WorkTabs.Items.Add(tab);
        }
        tab.Tag=content;
        WorkTabs.Visibility=Visibility.Visible;
        WorkTabs.SelectedItem = activate ? tab : WorkTabs.Items[0];
        ShowWorkspace();
    }

    internal bool ActivateWorkspace(Predicate<FrameworkElement> matches)
    {
        var tab = WorkTabs.Items.OfType<TabItem>().FirstOrDefault(item =>
            item.Tag is FrameworkElement workspace && matches(workspace));
        if (tab == null) return false;
        WorkTabs.SelectedItem = tab;
        return true;
    }

    internal void CloseWorkspace(FrameworkElement content)
    {
        var tab = WorkTabs.Items.OfType<TabItem>().FirstOrDefault(item => ReferenceEquals(item.Tag, content));
        if (tab != null) CloseWorkspaceTab(tab);
    }

    private void CloseWorkspaceTab(TabItem tab)
    {
        var returnTab = ReferenceEquals(WorkTabs.SelectedItem, tab) && tab.Tag is RuleDialog.MapEditorPanel editor
            ? editor.ReturnTab : null;
        if (tab.Tag is IDisposable workspace) workspace.Dispose();
        WorkTabs.Items.Remove(tab);
        if (returnTab != null && WorkTabs.Items.Contains(returnTab)) WorkTabs.SelectedItem = returnTab;
        else if (WorkTabs.SelectedItem == null) WorkTabs.SelectedIndex = 0;
        WorkTabs.Visibility = WorkTabs.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void MapSaved(MapRule rule, RuleDialog.MapEditorPanel editor)
    {
        foreach (var tab in WorkTabs.Items.OfType<TabItem>())
        {
            if (ReferenceEquals(tab.Tag, editor)) SetWorkspaceTitle(tab, $"Подмена · {rule.Name}");
            else if (tab.Tag is RuleDialog.MapListPanel list)
                list.MapSaved(rule, ReferenceEquals(editor.ReturnTab?.Tag, list));
        }
    }

    internal void ScriptSaved(ScriptRule rule, ScriptRuleEditor editor)
    {
        foreach (var tab in WorkTabs.Items.OfType<TabItem>())
        {
            if (ReferenceEquals(tab.Tag, editor)) SetWorkspaceTitle(tab, $"Скрипт · {rule.Name}");
            else if (tab.Tag is RuleDialog.ScriptListPanel scripts)
                scripts.ReloadAfterSave?.Invoke(rule.Id);
        }
    }

    private static void SetWorkspaceTitle(TabItem tab, string title)
    {
        if (tab.Header is StackPanel header && header.Children[0] is TextBlock caption) caption.Text = title;
        tab.ToolTip = title;
    }
    private void WorkspaceChanged(object sender,SelectionChangedEventArgs e){if(e.Source==WorkTabs && ToolWorkspace!=null)ShowWorkspace();}
    private void ShowWorkspace()
    {
        ToolWorkspace.Content=(WorkTabs.SelectedItem as TabItem)?.Tag;
        bool main=ToolWorkspace.Content==null; MainWorkspace.Visibility=main?Visibility.Visible:Visibility.Collapsed;
        ToolWorkspace.Visibility=main?Visibility.Collapsed:Visibility.Visible;
    }
    private ExchangeComparison? ComparisonPage => WorkTabs.Items.OfType<TabItem>()
        .Select(tab => tab.Tag).OfType<ExchangeComparison>().FirstOrDefault();
    internal ComparisonViewOptions ComparisonOptions { get; set; } = new();
    private void ImportHar(object s,RoutedEventArgs e)=>Run(()=>
    {
        var choose=new OpenFileDialog{Filter="HTTP Archive (*.har)|*.har|JSON (*.json)|*.json"};
        if(choose.ShowDialog(this)!=true)return;
        using var file=File.OpenRead(choose.FileName);
        if(file.Length>64*1024*1024)throw new IOException("Лимит файла HAR — 64 МиБ.");
        ImportJournal(file, Path.GetFileName(choose.FileName));
    });
    internal void ImportJournal(Stream file, string? fileName = null)
    {
        var items = JournalImport.ReadHar(file);
        session.Import(items, fileName);
        RefreshEntries();
    }
    private void CaptureHosts(object s,RoutedEventArgs e)
    {
        var root=Ui.Shell(this,"Хосты для журнала",out var w,520,490);
        var p=new StackPanel();
        p.Children.Add(Ui.HelpText("Выберите, запросы каких хостов записывать в журнал. Эти правила действуют на новые записи. Для просмотра содержимого HTTPS добавьте хост также в «Список HTTPS-хостов»."));
        var allow=Ui.Text(string.Join(Environment.NewLine,includedHosts),true);
        var deny=Ui.Text(string.Join(Environment.NewLine,excludedHosts),true);
        allow.Height=deny.Height=90;
        Ui.Field(p,"Включать · оставьте пустым для записи всех хостов",allow);
        Ui.Field(p,"Исключать · совпавший хост пропускается даже при включении",deny);
        p.Children.Add(Ui.HelpText("По одному имени на строку. Маска *.example.test охватывает поддомены, например api.example.test. Для самого example.test добавьте отдельную строку."));
        Ui.Dock(root,Ui.Button("Применить",()=>{
            static string[] Lines(TextBox b)=>b.Text.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            if (SaveJournalHosts(Lines(allow), Lines(deny))) w.DialogResult = true;
        }),Dock.Bottom);
        root.Children.Add(new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        w.ShowDialog();
    }
    private void SetHostPolicy()
    {
        var allow=includedHosts;var deny=excludedHosts;
        static bool Match(string host,string pattern)=>pattern.StartsWith("*.",StringComparison.Ordinal)
            ?host.EndsWith(pattern[1..],StringComparison.OrdinalIgnoreCase):host.Equals(pattern,StringComparison.OrdinalIgnoreCase);
        session.IncludeInJournal=host=>!deny.Any(p=>Match(host,p)) && (allow.Length==0||allow.Any(p=>Match(host,p)));
    }

    private void SetJournalHost(string host, bool include)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        string[] WithHost(string[] entries) => entries.Contains(host, comparer) ? entries : [.. entries, host];
        string[] WithoutHost(string[] entries) => entries.Where(entry => !comparer.Equals(entry, host)).ToArray();
        if (!SaveJournalHosts(include ? WithHost(includedHosts) : WithoutHost(includedHosts),
                include ? WithoutHost(excludedHosts) : WithHost(excludedHosts))) return;
        if (include && session.IncludeInJournal?.Invoke(host) == false)
            Feedback.Text = $"Хост {host} добавлен в список включения, но попадает под маску исключения.";
    }

    private bool SaveJournalHosts(string[] included, string[] excluded)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        if (includedHosts.SequenceEqual(included, comparer) && excludedHosts.SequenceEqual(excluded, comparer)) return true;
        var previous = (includedHosts, excludedHosts);
        (includedHosts, excludedHosts) = (included, excluded);
        if (!SavePreferences())
        {
            (includedHosts, excludedHosts) = previous;
            return false;
        }
        SetHostPolicy();
        return true;
    }
    private void AddComparisonMenu(ContextMenu menu,Exchange x)
    {
        AddMenu(menu,IconKind.Compare,"Добавить в сравнение",()=>ShowComparison(x, null)).InputGestureText = compareShortcut;
        if(ComparisonPage?.Left is {} first && first != x)
            AddMenu(menu,IconKind.Compare,$"Сравнить с #{first.Id}",()=>ShowComparison(first, x));
    }

    private void CompareJournalSelection()
    {
        var selected = SelectedJournalRows();
        if (selected.Length == 0) return;
        var page = selected.Length == 1 ? ComparisonPage ?? new ExchangeComparison(this) : new ExchangeComparison(this);
        bool activate = selected.Length > 1 || page.Candidates.Items.Count > 0;
        foreach (var row in selected) page.AddEntry(row, selectRight: selected.Length == 1 && activate);
        if (page.Candidates.Items.Count == 0) return;
        OpenWorkspace("Сравнение запросов", page, activate);
        if (!activate) Feedback.Text = $"Запрос добавлен в сравнение. Выберите ещё один запрос и нажмите {compareShortcut}.";
    }
    private void CompareRequests(object sender, RoutedEventArgs e)
    {
        ShowComparison(null, null);
    }

    private void ShowComparison(Exchange? left, Exchange? right)
    {
        var page = right != null ? new ExchangeComparison(this) : ComparisonPage ?? new ExchangeComparison(this);
        if (left != null) page.AddEntry(left);
        if (right != null) page.AddEntry(right);
        OpenWorkspace("Сравнение запросов", page);
    }
    private static TreeViewItem JsonNode(string label,JsonElement element)
    {
        var kind = element.ValueKind;
        int count = kind switch
        {
            JsonValueKind.Array => element.GetArrayLength(),
            JsonValueKind.Object => element.GetPropertyCount(),
            _ => -1
        };
        string value = kind switch
        {
            JsonValueKind.Array => $"[]  элементов: {count}",
            JsonValueKind.Object => $"{{}}  полей: {count}",
            _ => element.GetRawText()
        };
        string brush = kind switch
        {
            JsonValueKind.String => "TreeString",
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => "TreeScalar",
            JsonValueKind.Null => "JsonNull",
            _ => "Muted"
        };
        var header = new TextBlock();
        var key = new Run(label);
        key.SetResourceReference(TextElement.ForegroundProperty, "TreeKey");
        var token = new Run(value);
        token.SetResourceReference(TextElement.ForegroundProperty, brush);
        header.Inlines.Add(key);
        header.Inlines.Add(new Run("  "));
        header.Inlines.Add(token);
        header.SetResourceReference(TextBlock.TextWrappingProperty,"DataTextWrapping");
        var node = new TreeViewItem { Header = header };
        TextSearch.SetText(node, label);
        AutomationProperties.SetName(node, label + "  " + value);
        if (count <= 0) return node;
        node.Items.Add("…");
        node.Expanded+=(_,e)=>{
            if(e.OriginalSource!=node || node.Items.Count!=1 || node.Items[0] is not string)return;
            node.Items.Clear();
            if(element.ValueKind==JsonValueKind.Object)
                foreach(var field in element.EnumerateObject()) node.Items.Add(JsonNode(field.Name,field.Value));
            else {int i=0;foreach(var item in element.EnumerateArray())node.Items.Add(JsonNode($"[{i++}]",item));}
        };
        return node;
    }
    private TabItem JsonTree(bool response)
    {
        var tree=new TreeView();
        tree.SetResourceReference(ScrollViewer.HorizontalScrollBarVisibilityProperty,"DataHorizontalScroll");
        void Render()
        {
            tree.Items.Clear();
            var body=(response?Selected?.Response:Selected?.Request)?.Body;
            if(body==null || body.Length==0)return;
            try{using var json=JsonDocument.Parse(body);var node=JsonNode("$",json.RootElement.Clone());tree.Items.Add(node);node.IsExpanded=true;}
            catch(JsonException){tree.Items.Add("Тело не содержит полного JSON.");}
        }
        tree.IsVisibleChanged+=(_,_)=>{if(tree.IsVisible)Render();};
        Journal.SelectionChanged+=(_,_)=>{if(tree.IsVisible)Render();};
        return Tab("Дерево",tree);
    }
}
