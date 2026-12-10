using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private async Task ChangeSystemProxy(bool captureLocalhost = false)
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
        if (started && !await StartCaptureWithHttps()) return;
        int port = session.Port;
        try
        {
            await Task.Run(() => systemProxy.Enable(target, port, captureLocalhost));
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
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        if (!session.Running)
        {
            var manual = Command("Начать ручной захват", () => RunCaptureAction(() => StartCaptureWithHttps()), toggle: false, icon: "Play");
            Describe(manual, $"Укажите {Address} в настройках прокси приложения.");
            menu.Items.Add(manual);
        }
        if (systemProxy != null)
        {
            string label;
            string icon;
            if (systemProxy.ActiveTarget != null)
                (label, icon) = ($"Отключить прокси {systemProxy.PlatformName}", "Disconnect");
            else if (systemProxy.HasRecovery)
                (label, icon) = ("Восстановить прокси", "Restore");
            else
                (label, icon) = ($"Подключить прокси {systemProxy.PlatformName}", "Connect");
            var system = Command(label, () => RunCaptureAction(() => ChangeSystemProxy()), toggle: false, icon: icon);
            if (icon == "Connect") Describe(system, "Направить запросы приложений с системным прокси через TraceDesk.");
            menu.Items.Add(system);
            if (icon == "Connect" && systemProxy.SupportsLocalhostCapture)
            {
                var localhost = Command("Подключить прокси Windows с захватом localhost",
                    () => RunCaptureAction(() => ChangeSystemProxy(captureLocalhost: true)), toggle: false, icon: "Connect");
                Describe(localhost, "Направить через TraceDesk также запросы к локальным адресам на всех портах.");
                menu.Items.Add(localhost);
            }
        }
        var anchor = session.Running ? CaptureOptionsButton : CaptureButton;
        FlyoutBase.SetAttachedFlyout(anchor, menu);
        FlyoutBase.ShowAttachedFlyout(anchor);

        static void Describe(MenuItem item, string detail)
        {
            string title = (string)item.Header!;
            AutomationProperties.SetName(item, title);
            AutomationProperties.SetHelpText(item, detail);
            item.Header = new StackPanel
            {
                MaxWidth = 300,
                Children = { new TextBlock { Text = title, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap }, ToolEditorUi.Note(detail) }
            };
        }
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
        CaptureOptionsButton.IsVisible = CaptureOptionsDivider.IsVisible = session.Running && systemProxy != null;
        if (session.Running && systemProxy?.ActiveTarget != null)
            CaptureState.Text = systemProxy.CapturesLocalhost
                ? "Захват включён · Windows с localhost"
                : $"Захват включён · {systemProxy.PlatformName}";
    }
}
