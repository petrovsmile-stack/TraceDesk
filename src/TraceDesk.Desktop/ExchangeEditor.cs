using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

internal sealed class ExchangeEditor
{
    private readonly Window window;
    private readonly Packet starting;
    private readonly TextBox method = Ui.Text(), url = Ui.Text(), status = Ui.Text();
    private readonly JsonTextView body = new(editable: true), outputBody = new();
    private readonly PairEditor headers = new(), query = new();
    private List<KeyValuePair<string,string>> displayedQuery = [];
    private readonly TextBox output = Ui.Text("",true,true);
    private Button? resultLink;
    private readonly TabControl tabs = new();
    private readonly CheckBox credentials = new(){ Content="Сохранить исходные Authorization и Cookie", Margin=new Thickness(4) };
    private readonly TraceSession session;
    private readonly Exchange? original;
    private readonly PendingPause? pause;
    private readonly bool response;
    private bool syncing;
    private bool restoreBodyRequired;
    private Exchange? result;
    private readonly Action<Exchange> selectResult;

    public ExchangeEditor(Window owner,TraceSession session,Action<Exchange> selectResult,Exchange? source=null,PendingPause? pause=null)
    {
        this.session=session; original=source;this.pause=pause;this.selectResult=selectResult;
        response=pause?.Stage.Equals("Response",StringComparison.OrdinalIgnoreCase)==true;
        starting=pause?.Message.Clone() ?? source?.Request.Clone() ?? new Packet {Method="GET",Url=""};
        var caption=pause==null?(source==null?"Новый запрос":$"Изменить и повторить · #{source.Id}"):$"На паузе · {pause.RuleName}";
        var layout=Ui.Shell(owner,caption,out window,830,650,wrapControl:true);
        var top=new StackPanel();Ui.Dock(layout,top,Dock.Top);
        if (pause!=null) top.Children.Add(new TextBlock{Text=$"{pause.Request.Method}  {pause.Request.Url}",FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)});
        if(response){status.Text=starting.Status.ToString();Ui.Field(top,"Статус ответа",status);}
        else
        {
            var row=new DockPanel();method.Text=starting.Method;method.Width=86;
            Ui.Dock(row,method,Dock.Left);url.Text=starting.Url;row.Children.Add(url);
            Ui.Field(top,"Метод и полный URL",row);
            if(source==null && pause==null)top.Children.Add(Ui.Button("Вставить cURL…",()=>{
                var text=Ui.Ask(window,"Импорт cURL",Clipboard.ContainsText()?Clipboard.GetText():"",true);
                if(text==null)return;
                try{var parsed=CurlImport.Parse(text);method.Text=parsed.Method;url.Text=parsed.Url;
                    headers.Load(parsed.Headers.Select(h=>KeyValuePair.Create(h.Name,h.Value)));
                    starting.Body=parsed.Body;body.Text=parsed.Text;}
                catch(Exception ex){Ui.Error(window,ex.Message);}
            }));
        }
        body.Text=starting.Text;
        var initialHeaders=starting.Headers.Where(h=>source==null||!Sensitive(h.Name));
        headers.Load(initialHeaders.Select(h=>KeyValuePair.Create(h.Name,h.Value)));
        tabs.Items.Add(MainWindow.Tab("Заголовки",headers));
        if(!response)
        {
            tabs.Items.Add(MainWindow.Tab("Параметры URL",query));UpdateQuery();
            url.TextChanged+=(_,_)=>{UpdateQuery();RefreshCredentials();};
            query.Changed+=UpdateUrlFromQuery;
        }
        var bodyPanel=new DockPanel();
        Ui.Dock(bodyPanel,Ui.Button(IconKind.Script, "Форматировать JSON",()=>
        {
            try{body.Text=Ui.FormatJson(body.Text);body.ClearValue(Control.BorderBrushProperty);}
            catch(JsonException ex){Invalid(body,ex.Message);}
        }),Dock.Bottom);
        bodyPanel.Children.Add(body);tabs.Items.Add(MainWindow.Tab("Тело",bodyPanel));
        if(source!=null)
        {
            top.Children.Add(credentials);
            credentials.Checked+=(_,_)=>ApplyCredentials(true);credentials.Unchecked+=(_,_)=>ApplyCredentials(false);
            RefreshCredentials();
            restoreBodyRequired=source.RequestTruncated;
            if(restoreBodyRequired)
            {
                body.Clear();body.TextChanged+=(_,_)=>restoreBodyRequired=false;
                var warning = new TextBlock { Text = "Сохранённое тело усечено. Введите полное тело перед отправкой." };
                warning.SetResourceReference(TextBlock.ForegroundProperty, "Error");
                top.Children.Add(warning);
            }
        }
        var bottom=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,8,0,0)};
        Ui.Dock(layout,bottom,Dock.Bottom);
        if(pause==null)
        {
            var responsePanel=new DockPanel();
            resultLink=Ui.Button(IconKind.Search, "Открыть запись в журнале",()=>{if(result!=null)selectResult(result);});
            resultLink.IsEnabled=false;
            resultLink.HorizontalAlignment=HorizontalAlignment.Right;
            Ui.Dock(responsePanel,resultLink,Dock.Bottom);
            output.MaxHeight = 135;
            Ui.Dock(responsePanel,output,Dock.Top);
            responsePanel.Children.Add(outputBody);
            tabs.Items.Add(MainWindow.Tab("Ответ",responsePanel));
            bottom.Children.Add(Ui.Primary(Ui.AsyncButton(IconKind.Send, "Отправить",Send)));
        }
        else
        {
            bottom.Children.Add(Ui.Button(IconKind.Close, "Отменить обмен",()=>{pause.Cancel();window.Close();}));
            bottom.Children.Add(Ui.Primary(Ui.Button(IconKind.Play, "Продолжить",()=>
            {
                try
                {
                    if (!response) UpdateUrlFromQuery();
                    bool changed = (response ? status.Text != starting.Status.ToString() :
                        method.Text != starting.Method || url.Text != starting.Url) ||
                        body.Text != starting.Text ||
                        !headers.Values().SequenceEqual(starting.Headers.Select(h => KeyValuePair.Create(h.Name, h.Value)));
                    pause.Continue(changed ? Read() : null);
                    window.Close();
                }
                catch(Exception ex){Ui.Error(window,ex.Message);}
            })));
        }
        layout.Children.Add(tabs);
    }

    private static bool Sensitive(string name)=> name.Equals("Authorization",StringComparison.OrdinalIgnoreCase)||name.Equals("Cookie",StringComparison.OrdinalIgnoreCase);
    private void RefreshCredentials()
    {
        if(original==null)return;
        bool same=Uri.TryCreate(url.Text,UriKind.Absolute,out _)&&CaptureTools.SameOrigin(original.Request.Url,url.Text);
        bool available=original.Request.Headers.Any(h=>Sensitive(h.Name));
        credentials.IsEnabled=available&&same;
        credentials.ToolTip=available?(same?"Применяется только к текущему повтору":"Адрес назначения изменён"):"Исходные заголовки отсутствуют";
        if(!credentials.IsEnabled)credentials.IsChecked=false;
    }
    private void ApplyCredentials(bool include)
    {
        if(original==null)return;
        var list=headers.Values().Where(p=>!Sensitive(p.Key)).ToList();
        if(include)list.AddRange(original.Request.Headers.Where(h=>Sensitive(h.Name)).Select(h=>KeyValuePair.Create(h.Name,h.Value)));
        headers.Load(list);
    }
    private void UpdateUrlFromQuery()
    {
        if (syncing || !Uri.TryCreate(url.Text, UriKind.Absolute, out var uri)) return;
        var values = query.Values();
        if (values.SequenceEqual(displayedQuery)) return;
        syncing = true;
        try { url.Text = new UriBuilder(uri) { Query = string.Join("&", values.Select(p =>
            $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}")) }.Uri.AbsoluteUri;
            displayedQuery = values; }
        finally { syncing = false; }
    }

    private void UpdateQuery()
    {
        if(syncing)return;
        syncing=true;
        try
        {
            query.Load(Uri.TryCreate(url.Text,UriKind.Absolute,out var uri)?MainWindow.ParseQuery(uri):[]);
            displayedQuery = query.Values();
        }
        finally{syncing=false;}
    }

    private static void Invalid(Control control,string reason)
    {
        control.SetResourceReference(Control.BorderBrushProperty,"Error");control.ToolTip=reason;control.Focus();
    }

    private Packet Read()
    {
        var p=starting.Clone();
        foreach(var control in new Control[]{method,url,status,body})control.ClearValue(Control.BorderBrushProperty);
        if(response)
        {
            if(!int.TryParse(status.Text,out var code)||code is <200 or >599)
            {Invalid(status,"Введите статус 200–599.");throw new InvalidOperationException("Введите итоговый HTTP-статус от 200 до 599.");}
            p.Status=code;
        }
        else
        {
            if(!Uri.TryCreate(url.Text,UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https")||uri.UserInfo.Length!=0)
            {Invalid(url,"Введите полный HTTP(S) URL.");throw new InvalidOperationException("Введите полный HTTP(S) URL без учётных данных.");}
            if(pause!=null&&!CaptureTools.SameOrigin(starting.Url,url.Text))
            {Invalid(url,"На паузе можно менять путь и параметры.");throw new InvalidOperationException("Хост, схема и порт должны совпадать с исходным запросом.");}
            var verb=method.Text.Trim().ToUpperInvariant();
            if(!System.Text.RegularExpressions.Regex.IsMatch(verb,@"^[!#$%&'*+\-.^_\x60|~0-9A-Z]+$"))
            {Invalid(method,"Проверьте метод.");throw new InvalidOperationException("Некорректный HTTP-метод.");}
            p.Method=verb;p.Url=uri.AbsoluteUri;
        }
        p.Headers=headers.Values().Select(item=>new Header(item.Key,item.Value)).ToList();
        if(p.Headers.Any(h=>h.Value.Contains('\r')||h.Value.Contains('\n')||!System.Text.RegularExpressions.Regex.IsMatch(h.Name,@"^[!#$%&'*+\-.^_\x60|~0-9A-Za-z]+$")))
        {tabs.SelectedIndex=0;throw new InvalidOperationException("Проверьте имя и значение заголовка.");}
        if(restoreBodyRequired)throw new InvalidOperationException("Введите полное тело запроса.");
        if(body.Text!=starting.Text || original?.RequestTruncated==true)p.Text=body.Text;
        if(body.Text.Length>0 && p.Headers.Any(h=>h.Name.Equals("Content-Type",StringComparison.OrdinalIgnoreCase)&&h.Value.Contains("json",StringComparison.OrdinalIgnoreCase)))
            try{using var parsed=JsonDocument.Parse(body.Text);}catch(JsonException ex){Invalid(body,ex.Message);throw;}
        return p;
    }
    private async Task Send()
    {
        if(!session.Running)throw new InvalidOperationException("Сначала включите захват в основном окне.");
        result=await session.SendAsync(Read(),original?.Id);
        var summary = $"Запись #{result.Id}   ·   HTTP {result.Response.Status}   ·   {result.DurationMs} мс";
        if (result.Note.Length > 0) summary += Environment.NewLine + result.Note;
        output.Text=$"{summary}{Environment.NewLine}{Environment.NewLine}{MainWindow.HeaderText(result.Response)}";
        outputBody.Text=Ui.PrettyBody(result.Response.Text);
        if (resultLink != null) resultLink.IsEnabled = true;
        tabs.SelectedIndex=tabs.Items.Count-1;
    }
    public void Show()=>window.Show();
}

