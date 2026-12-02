using Avalonia.Controls;
using Avalonia.Interactivity;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private async void ToggleSystemProxy(object? sender, RoutedEventArgs e) => await RunCaptureAction(async () =>
    {
        if (systemProxy == null) return;
        if (systemProxy.HasRecovery)
        {
            ShowProxyRestoreResult(await Task.Run(systemProxy.Restore));
            return;
        }

        var targets = await Task.Run(systemProxy.Targets);
        var target = await SelectProxyTarget(targets);
        if (target == null || closing) return;

        bool started = !session.Running;
        if (started) session.Start(settings.Port);
        int port = session.Port;
        try
        {
            await Task.Run(() => systemProxy.Enable(target, port));
            Feedback.Text = $"Системный прокси подключён · {target.Name}";
        }
        catch
        {
            if (started && !systemProxy.OwnsRecovery) await session.StopAsync();
            throw;
        }
    });

    private async Task<SystemProxyTarget?> SelectProxyTarget(IReadOnlyList<SystemProxyTarget> targets)
    {
        if (targets.Count == 0) throw new InvalidOperationException("Нет доступных сетевых служб.");
        if (targets.Count == 1) return targets[0];
        var choice = new ComboBox { ItemsSource = targets, SelectedIndex = 0, MinWidth = 250 };
        bool accepted = await Dialog("Сетевая служба macOS", choice, "Подключить");
        return accepted ? choice.SelectedItem as SystemProxyTarget : null;
    }

    private async Task RestoreOwnedSystemProxy()
    {
        if (systemProxy?.OwnsRecovery == true)
            ShowProxyRestoreResult(await Task.Run(systemProxy.Restore));
    }

    private void ShowProxyRestoreResult(ProxyRestoreResult result) => Feedback.Text = result switch
    {
        ProxyRestoreResult.Restored => "Прежние настройки прокси восстановлены.",
        ProxyRestoreResult.ChangedExternally => "Сохранены системные настройки, изменённые вне TraceDesk.",
        _ => "Прежние настройки прокси уже действуют."
    };

    private void UpdateSystemProxyState()
    {
        SystemProxyButton.IsVisible = systemProxy != null;
        if (systemProxy == null) return;
        var active = systemProxy.ActiveTarget;
        string label = active != null ? $"Отключить {systemProxy.PlatformName}"
            : systemProxy.HasRecovery ? "Восстановить прокси"
            : $"Подключить {systemProxy.PlatformName}";
        SystemProxyButton.Content = label;
        ToolTip.SetTip(SystemProxyButton, active != null ? $"{label} · {active.Name}" : label);
        if (session.Running && active != null) CaptureState.Text = $"Захват включён · {systemProxy.PlatformName}";
    }
}
