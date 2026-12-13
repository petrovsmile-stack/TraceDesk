using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Media;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private McpService? mcpService;
    private CancellationTokenSource? mcpStop;
    private Task? mcpServer;

    internal void StartMcpJournal()
    {
        if (mcpStop != null) return;
        mcpStop = new CancellationTokenSource();
        var token = mcpStop.Token;
        var service = new McpService(session, token);
        mcpService = service;
        mcpServer = RunServer();

        async Task RunServer()
        {
            try
            {
                await Task.Run(() => JournalMcp.ServeAvalonia(profileDirectory, Dispatch, token), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SocketException or ArgumentException)
            {
                AppDiagnostics.Error("Сбой сервера MCP", ex);
                mcpService = null;
                settingsWindow?.DisableMcp();
                Feedback.Text = "Не удалось запустить MCP. " + ex.Message;
            }
        }

        async Task<McpReply> Dispatch(McpRequest request, CancellationToken requestToken)
        {
            if (request.Name?.StartsWith("journal_", StringComparison.Ordinal) == true)
                return service.Execute(request, requestToken);
            return await Dispatcher.UIThread.InvokeAsync(() => service.Execute(request, requestToken),
                DispatcherPriority.Background, requestToken);
        }
    }

    private async Task StopMcpJournal()
    {
        if (mcpStop == null) return;
        mcpStop.Cancel();
        await mcpServer!;
        mcpStop.Dispose();
        mcpStop = null;
        mcpServer = null;
        mcpService = null;
    }

    private SettingsSection CreateMcpSettingsSection()
    {
        if (mcpService is not { } service)
            return new(Note("Служба MCP недоступна."), () => false, () => true, () => { });
        static CheckBox Permission(string label, bool allowed)
        {
            var box = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = allowed };
            AutomationProperties.SetName(box, label);
            return box;
        }
        var sensitive = Permission("Передавать заголовки авторизации и cookies по запросу", service.AllowSensitive);
        var live = Permission("Разрешить действия с трафиком loopback", service.AllowLoopbackActions);
        var options = new StackPanel
        {
            Spacing = 13,
            Children =
            {
                SettingsHeading("Разрешения действуют до закрытия TraceDesk"),
                Note("Подключённый MCP-клиент может читать журнал и редактировать правила."),
                SettingsDivider(), sensitive, SettingsDivider(), live,
                Note("Действия с трафиком включают отправку запросов, активацию правил и управление очередью пауз на локальных адресах.")
            }
        };
        void Save()
        {
            service.AllowSensitive = sensitive.IsChecked == true;
            service.AllowLoopbackActions = live.IsChecked == true;
        }
        return new(options, () => sensitive.IsChecked != service.AllowSensitive || live.IsChecked != service.AllowLoopbackActions,
            () => true, Save, sensitive);
    }
}
