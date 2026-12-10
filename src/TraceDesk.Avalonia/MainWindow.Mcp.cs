using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Interactivity;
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
        McpAccessMenu.IsEnabled = true;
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
                McpAccessMenu.IsEnabled = false;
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

    private async void OpenMcpSettings(object? sender, RoutedEventArgs e)
    {
        if (mcpService is not { } service) return;
        var sensitive = new CheckBox
        {
            Content = "Передавать заголовки авторизации и cookies по запросу",
            IsChecked = service.AllowSensitive
        };
        var live = new CheckBox
        {
            Content = "Разрешить действия с трафиком loopback",
            IsChecked = service.AllowLoopbackActions
        };
        var options = new StackPanel
        {
            Width = 500, Spacing = 7,
            Children =
            {
                Note("Подключённый MCP-клиент может читать журнал и редактировать правила. " +
                     "Разрешения ниже действуют до закрытия TraceDesk."),
                sensitive, live,
                Note("Действия с трафиком включают отправку запросов, активацию правил и управление очередью пауз на локальных адресах.")
            }
        };
        if (await Dialog("Доступ MCP", options, "Применить"))
        {
            service.AllowSensitive = sensitive.IsChecked == true;
            service.AllowLoopbackActions = live.IsChecked == true;
        }
    }
}
