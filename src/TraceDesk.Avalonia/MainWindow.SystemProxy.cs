using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using System.Globalization;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private const string StartProxyLabel = "Запустить прокси";
    private const string StopProxyLabel = "Остановить прокси";
    private const string StartManualLabel = "Запустить вручную";
    private const string ProxyStopped = "Прокси остановлен";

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
        await EnableSystemCapture(systemProxy, target, captureLocalhost, stopOnFailure: started);
    }

    private async Task EnableSystemCapture(SystemProxyConnection proxy, SystemProxyTarget target, bool captureLocalhost, bool stopOnFailure)
    {
        int port = session.Port;
        try
        {
            await Task.Run(() => proxy.Enable(target, port, captureLocalhost));
            ShowProxyStatus(target);
        }
        catch
        {
            if (stopOnFailure && !proxy.OwnsRecovery) await session.StopAsync();
            throw;
        }
    }

    private void ShowProxyStatus(SystemProxyTarget target)
    {
        string connected = $"Системный прокси подключён · {target.Name}";
        if (!string.IsNullOrEmpty(Feedback.Text) && Feedback.Text != connected && Feedback.Text != target.Name) return;
        var face = new Typeface(Feedback.FontFamily, Feedback.FontStyle, Feedback.FontWeight, Feedback.FontStretch);
        bool Fits(string text) => new FormattedText(text, CultureInfo.CurrentUICulture, Feedback.FlowDirection,
            face, Feedback.FontSize, Feedback.Foreground).Width <= Feedback.Bounds.Width;
        if (!compactFooter && Fits(connected)) Feedback.Text = connected;
        else Feedback.Text = compactFooter || Fits(target.Name) ? target.Name : "";
    }

    private void OpenCaptureOptions(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        if (!session.Running)
        {
            var manual = Command(StartManualLabel, () => RunCaptureAction(() => StartCaptureWithHttps()), toggle: false, icon: "Play");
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
            if (icon == "Connect") Describe(system, "Направлять запросы приложений с системным прокси через TraceDesk.");
            menu.Items.Add(system);
            if (icon == "Connect" && systemProxy.SupportsLocalhostCapture)
            {
                var localhost = Command($"Подключить прокси {systemProxy.PlatformName} с localhost",
                    () => RunCaptureAction(() => ChangeSystemProxy(captureLocalhost: true)), toggle: false, icon: "Connect");
                Describe(localhost, "Дополнительно направлять через TraceDesk запросы к локальным адресам на всех портах.");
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

    private void UpdateSystemProxyState(bool running)
    {
        CaptureOptionsButton.IsVisible = CaptureOptionsDivider.IsVisible = running && systemProxy != null;
        var mode = systemProxy?.ActiveTarget == null ? "Вручную" :
            systemProxy.CapturesLocalhost ? $"{systemProxy.PlatformName} + localhost" : systemProxy.PlatformName;
        CaptureState.Text = running ? $"Прокси активен · {mode}" : ProxyStopped;
    }
}
