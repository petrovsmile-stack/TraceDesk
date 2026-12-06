using System.Windows;
using TraceDesk.Core;
using System.Windows.Controls;
using System.Windows.Threading;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private McpService? mcp;
    private CancellationTokenSource? mcpStop;

    internal void StartMcpJournal()
    {
        var stop = new CancellationTokenSource();
        var token = stop.Token;
        var service = new McpService(session, token);
        mcp = service;
        mcpStop = stop;
        Closed += (_, _) =>
        {
            stop.Cancel();
            stop.Dispose();
        };
        _ = Task.Run(RunServer);

        async Task RunServer()
        {
            try { await JournalMcp.Serve(Dispatch, token); }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                AppDiagnostics.Error("Сбой сервера MCP", ex);
                throw;
            }
        }

        Task<McpReply> Dispatch(McpRequest request, CancellationToken requestToken) =>
            request.Name?.StartsWith("journal_", StringComparison.Ordinal) == true
                ? Task.FromResult(service.Execute(request, requestToken))
                : Dispatcher.InvokeAsync(() => service.Execute(request, requestToken), DispatcherPriority.Background, requestToken).Task;
    }

    private void OpenMcpSettings(object sender, RoutedEventArgs e)
    {
        var service = mcp;
        if (service == null) return;
        var root = Ui.Shell(this, "Доступ MCP", out var dialog, 590, 290);
        Ui.Dock(root, Ui.HelpText("Подключённый MCP-клиент может читать журнал и редактировать правила. " +
            "Разрешения ниже действуют до закрытия TraceDesk."), Dock.Top);
        var sensitive = new CheckBox { Content = "Передавать заголовки авторизации и cookies по запросу", IsChecked = service.AllowSensitive, Margin = new Thickness(4) };
        var live = new CheckBox { Content = "Разрешить действия с трафиком loopback", IsChecked = service.AllowLoopbackActions, Margin = new Thickness(4) };
        Ui.Dock(root, sensitive, Dock.Top);
        Ui.Dock(root, live, Dock.Top);
        Ui.Dock(root, Ui.HelpText("Действия с трафиком включают отправку запросов, активацию правил и управление очередью пауз на локальных адресах."), Dock.Top);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Ui.Button("Отмена", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        footer.Children.Add(cancel);
        footer.Children.Add(Ui.Primary(Ui.Button("Применить", () =>
        {
            service.AllowSensitive = sensitive.IsChecked == true;
            service.AllowLoopbackActions = live.IsChecked == true;
            dialog.DialogResult = true;
        })));
        Ui.Dock(root, footer, Dock.Bottom);
        dialog.ShowDialog();
    }
}
