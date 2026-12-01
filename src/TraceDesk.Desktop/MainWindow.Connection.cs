using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private bool sampleInFlight;

    private void StartListener()
    {
        if (session.Running) return;
        try { session.Start(port); }
        catch (System.Net.Sockets.SocketException ex) when (ex.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse)
        {
            throw new InvalidOperationException($"Порт {port} занят. Освободите его или выберите другой в настройках.", ex);
        }
    }

    private void CopyProxyAddress(object sender, RoutedEventArgs e)
    {
        var address = $"127.0.0.1:{(session.Running ? session.Port : port)}";
        Run(() => Clipboard.SetText(address));
    }

    private void UpdateProxyButtonLabel(double width) =>
        IconGlyph.SetIconOnly(SystemProxyButton, IconGlyph.GetKind(SystemProxyButton) == IconKind.Disconnect || width < 710);

    private void UpdateConnectionUi(bool refreshRouting = false)
    {
        if (!initialized) return;
        bool running = session.Running;
        if (refreshRouting)
        {
            bool recover = session.SystemProxy.HasRecovery;
            SystemProxyButton.SetResourceReference(StyleProperty, !running && !recover ? "PrimaryButton" : "ToolButton");
            SystemProxyButton.Content = session.SystemProxy.EnabledThisRun ? "Отключить Windows" :
                recover ? "Восстановить прокси Windows" : "Подключить Windows";
            IconGlyph.SetKind(SystemProxyButton, session.SystemProxy.EnabledThisRun ? IconKind.Disconnect :
                recover ? IconKind.Restore : IconKind.Connect);
            UpdateProxyButtonLabel(CommandBar.ActualWidth);
            SystemProxyButton.ToolTip = session.SystemProxy.EnabledThisRun ? "Отключить Windows и восстановить прежние настройки прокси" :
                recover ? "Вернуть прежние настройки прокси текущего пользователя." :
                "Начать захват и направить через TraceDesk запросы приложений, использующих прокси Windows.";
        }

        EmptyJournal.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = running ? "Ожидание запросов" : "Захват трафика";
        EmptyConnectButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        SampleRequestButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        SampleRequestButton.IsEnabled = running && !sampleInFlight;
        SampleMenuItem.IsEnabled = SampleRequestButton.IsEnabled;
        EmptyHint.Text = !running
            ? "Подключите браузер и приложения через системный прокси. Для ручной настройки клиента выберите «Начать захват» на панели сверху."
            : session.SystemProxy.EnabledThisRun
                ? "Прокси Windows подключён. Выполните действие в приложении или отправьте проверочный запрос."
                : $"Укажите 127.0.0.1:{session.Port} в настройках прокси клиента или нажмите «Подключить Windows».";
    }

    private void ToggleSystemProxy(object sender, RoutedEventArgs e) => Run(() =>
    {
        try
        {
            if (session.SystemProxy.HasRecovery)
            {
                session.SystemProxy.Restore();
                return;
            }
            StartListener();
            session.SystemProxy.Enable(session.Port);
        }
        finally { UpdateCapture(); }
    });

    private async void SendSampleRequest(object sender, RoutedEventArgs e)
    {
        if (!session.Running || sampleInFlight) return;
        sampleInFlight = true;
        UpdateConnectionUi();
        await Guard(async () =>
        {
            try
            {
                using var client = new HttpClient(new SocketsHttpHandler
                {
                    Proxy = new WebProxy(IPAddress.Loopback.ToString(), session.Port),
                    AllowAutoRedirect = false,
                    UseCookies = false
                }) { Timeout = TimeSpan.FromMinutes(3) };
                using var response = await client.GetAsync(TraceSession.SampleUrl, HttpCompletionOption.ResponseHeadersRead);
                var captured = session.Snapshot().LastOrDefault(x => x.Request.Url == TraceSession.SampleUrl);
                if (captured != null)
                {
                    OpenEntry(captured);
                    ResponseTabs.SelectedIndex = 1;
                }
            }
            catch (HttpRequestException) when (!session.Running) { }
            finally
            {
                sampleInFlight = false;
                UpdateConnectionUi();
            }
        });
    }

    private void EditSelectedMap(object sender, RoutedEventArgs e)
    {
        if (Selected is { IsTunnel: false } entry) EditLocalMap(entry);
    }

    private void EditLocalMap(Exchange entry)
    {
        var rule = RuleDialog.EditMap(this, session.Rules, entry);
        if (rule == null) return;
        foreach (var list in WorkTabs.Items.OfType<TabItem>().Select(tab=>tab.Tag).OfType<RuleDialog.MapListPanel>())
            list.MapSaved(rule);
    }
}
