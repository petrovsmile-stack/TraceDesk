using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private async Task ChangeSystemProxy()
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
    }

    private void OpenCaptureOptions(object? sender, RoutedEventArgs e)
    {
        if (systemProxy == null) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        if (session.Running)
        {
            string label;
            string icon;
            if (systemProxy.ActiveTarget != null)
                (label, icon) = ($"Отключить {systemProxy.PlatformName}", "Disconnect");
            else if (systemProxy.HasRecovery)
                (label, icon) = ("Восстановить прокси", "Restore");
            else
                (label, icon) = ($"Подключить {systemProxy.PlatformName}", "Connect");
            menu.Items.Add(Command(label, () => RunCaptureAction(ChangeSystemProxy), toggle: false, icon: icon));
        }
        else
        {
            menu.Items.Add(Command("Начать захват вручную", () => RunCaptureAction(() =>
            {
                session.Start(settings.Port);
                return Task.CompletedTask;
            }), toggle: false, icon: "Play"));
        }
        menu.ShowAt(CaptureOptionsButton);
    }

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
        CaptureOptionsButton.IsVisible = CaptureOptionsDivider.IsVisible = systemProxy != null;
        if (session.Running && systemProxy?.ActiveTarget != null)
            CaptureState.Text = $"Захват включён · {systemProxy.PlatformName}";
    }
}
