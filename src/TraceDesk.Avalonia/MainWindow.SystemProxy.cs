using Avalonia;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using System.Globalization;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private const string StartProxyLabel = "Запустить прокси";
    private const string StopProxyLabel = "Остановить прокси";
    private const string StartManualLabel = "Запустить вручную";
    private const string ProxyStopped = "Прокси остановлен";

    private Flyout? captureMenu;
    private bool PendingRecovery => systemProxy is { ActiveTarget: null, HasRecovery: true };
    private bool StartWithSystemProxy => systemProxy != null && settings.ProxyPlatform == systemProxy.PlatformName &&
        (!settings.CaptureLocalhost || systemProxy.SupportsLocalhostCapture) && !PendingRecovery;

    private void SaveCaptureMode(bool connect, bool localhost)
    {
        settings = settings with { ProxyPlatform = connect ? systemProxy?.PlatformName : null, CaptureLocalhost = connect && localhost };
        try { WritePreferences(settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Feedback.Text = "Не удалось сохранить режим запуска";
        }
    }

    private async Task RestoreSystemProxy()
    {
        if (systemProxy == null) return;
        bool disconnect = systemProxy.ActiveTarget != null;
        ShowProxyRestoreResult(await Task.Run(systemProxy.Restore));
        if (disconnect) SaveCaptureMode(false, false);
    }

    private async Task ConnectSystemProxy(bool captureLocalhost)
    {
        if (systemProxy == null || systemProxy.HasRecovery) return;
        var targets = await Task.Run(systemProxy.Targets);
        var target = await SelectProxyTarget(targets);
        if (target == null || closing) return;

        bool started = !session.Running;
        if (started && !await StartCaptureWithHttps()) return;
        await EnableSystemCapture(systemProxy, target, captureLocalhost, stopOnFailure: started);
        if (!started) SaveCaptureMode(true, captureLocalhost);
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

    private void CaptureGroupKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || e.KeyModifiers != KeyModifiers.Alt || systemProxy == null) return;
        e.Handled = true;
        if (captureMenu?.IsOpen != true) OpenCaptureOptions(sender, e);
    }

    private enum CaptureMode { Manual, System, Localhost }

    private CaptureMode CurrentCaptureMode()
    {
        bool running = session.Running;
        if (!(running ? systemProxy?.ActiveTarget != null : StartWithSystemProxy)) return CaptureMode.Manual;
        return (running ? systemProxy!.CapturesLocalhost : settings.CaptureLocalhost)
            ? CaptureMode.Localhost : CaptureMode.System;
    }

    private string ModeName(CaptureMode mode) => mode switch
    {
        CaptureMode.System => systemProxy!.PlatformName,
        CaptureMode.Localhost => $"{systemProxy!.PlatformName} + localhost",
        _ => "Вручную"
    };

    private string ModeIcon(CaptureMode mode) => mode switch
    {
        CaptureMode.System => systemProxy!.PlatformName == "Windows" ? "ProxyWindows" : "Connect",
        CaptureMode.Localhost => "ProxyLocalhost",
        _ => "ProxyManual"
    };

    private async Task SelectCaptureMode(CaptureMode mode)
    {
        if (systemProxy == null || PendingRecovery || mode == CurrentCaptureMode()) return;
        bool localhost = mode == CaptureMode.Localhost;
        if (!session.Running)
            SaveCaptureMode(mode != CaptureMode.Manual, localhost);
        else if (mode == CaptureMode.Manual)
            await RestoreSystemProxy();
        else if (systemProxy.ActiveTarget == null)
            await ConnectSystemProxy(localhost);
        else
        {
            int port = session.Port;
            await Task.Run(() => systemProxy.SetCaptureLocalhost(port, localhost));
            SaveCaptureMode(true, localhost);
        }
    }

    private void OpenCaptureOptions(object? sender, RoutedEventArgs e)
    {
        if (systemProxy == null || captureTransition != null) return;
        if (captureMenu?.IsOpen == true)
        {
            captureMenu.Hide();
            return;
        }

        var panel = new StackPanel { Width = 386 };
        var menu = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft, OverlayInputPassThroughElement = CaptureGroup,
            Content = panel, FlyoutPresenterClasses = { "captureModes" }
        };
        captureMenu = menu;
        var current = CurrentCaptureMode();
        string platform = systemProxy.PlatformName;
        bool keyboard = e is KeyEventArgs || CaptureOptionsButton.Classes.Contains(":focus-visible");
        if (PendingRecovery)
        {
            AddRow("Восстановить прокси", "Сначала восстановите настройки прокси. До этого доступен только ручной режим.",
                "Restore", false, RestoreSystemProxy);
        }
        else
        {
            if (session.Running)
            {
                var note = ToolEditorUi.Note("Режим изменится сразу. Прокси-сервер продолжит работать.");
                note.Margin = new Thickness(12, 6, 12, 8);
                panel.Children.Add(note);
                panel.Children.Add(new Separator { Margin = new Thickness(12, 0, 12, 4) });
            }
            AddMode(CaptureMode.Manual, $"Укажите {Address} в настройках прокси нужного приложения.");
            AddMode(CaptureMode.System, $"Для приложений с системным прокси {platform}." +
                (systemProxy.SupportsLocalhostCapture ? " Запросы к localhost обычно идут напрямую." : ""));
            if (systemProxy.SupportsLocalhostCapture)
                AddMode(CaptureMode.Localhost, $"Через прокси {platform} также пойдут запросы к localhost и 127.0.0.1, если приложение поддерживает этот режим.");
        }

        var choices = panel.Children.OfType<Button>().ToArray();
        panel.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (key.Key is not (Key.Up or Key.Down) || key.KeyModifiers != KeyModifiers.None) return;
            int index = Array.FindIndex(choices, button => button.IsFocused);
            choices[(index + (key.Key == Key.Up ? -1 : 1) + choices.Length) % choices.Length].Focus(NavigationMethod.Directional);
            key.Handled = true;
        }, RoutingStrategies.Tunnel);
        menu.Opened += (_, _) =>
        {
            CaptureOptionsButton.Classes.Add("open");
            CaptureModeChevron.Kind = "ChevronUp";
            var selected = choices.FirstOrDefault(b => b.Classes.Contains("current")) ?? choices[0];
            Dispatcher.UIThread.Post(() =>
            {
                if (menu.IsOpen) selected.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Pointer);
            }, DispatcherPriority.Input);
        };
        menu.Closed += (_, _) =>
        {
            captureMenu = null;
            CaptureOptionsButton.Classes.Remove("open");
            CaptureModeChevron.Kind = "ChevronDown";
            CaptureOptionsButton.Focus();
        };
        menu.ShowAt(CaptureGroup);

        void AddMode(CaptureMode mode, string detail) =>
            AddRow(ModeName(mode), detail, ModeIcon(mode), current == mode, () => SelectCaptureMode(mode));

        void AddRow(string title, string detail, string icon, bool selected, Func<Task> apply)
        {
            var glyph = new IconGlyph
            {
                Kind = icon, Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Top,
                Foreground = (IBrush)Application.Current!.Resources[icon is "ProxyManual" or "Restore" ? "Muted" : "Accent"]!
            };
            var text = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    ToolEditorUi.Note(detail)
                }
            };
            Grid.SetColumn(text, 1);
            var row = new Button
            {
                Classes = { "captureChoice" },
                Content = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 11, Children = { glyph, text } }
            };
            row.Classes.Set("current", selected);
            AutomationProperties.SetName(row, title);
            AutomationProperties.SetHelpText(row, selected ? $"Текущий режим. {detail}" : detail);
            row.Click += async (_, _) =>
            {
                menu.Hide();
                if (!selected) await RunCaptureAction(apply);
                if (!closing) CaptureOptionsButton.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Pointer);
            };
            panel.Children.Add(row);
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

    private void LayoutCaptureButton(bool compact)
    {
        double Measure(string text) => Math.Ceiling(new FormattedText(text, CultureInfo.CurrentUICulture,
            CaptureLabel.FlowDirection, new Typeface(CaptureLabel.FontFamily, CaptureLabel.FontStyle,
                CaptureLabel.FontWeight, CaptureLabel.FontStretch), CaptureLabel.FontSize, CaptureLabel.Foreground).Width) + 2;
        // Reserve the same space for either action. Center the icon and the actual caption together.
        CaptureButton.Width = compact ? 34 : Math.Max(159, 20 + 7 + 12 + Math.Max(Measure(StartProxyLabel), Measure(StopProxyLabel)));
        CaptureLabel.IsVisible = !compact;
    }

    private void UpdateSystemProxyState(bool running)
    {
        CaptureOptionsButton.IsVisible = systemProxy != null;
        var mode = CurrentCaptureMode();
        string name = ModeName(mode);
        CaptureModeIcon.Kind = ModeIcon(mode);
        CaptureState.Text = $"{(running ? "Прокси активен" : ProxyStopped)} · {name}";
        string action = $"{CaptureLabel.Text} · {name}";
        ToolTip.SetTip(CaptureButton, action);
        AutomationProperties.SetName(CaptureButton, action);
        string choice = $"Режим прокси · {name}";
        ToolTip.SetTip(CaptureOptionsButton, choice);
        AutomationProperties.SetName(CaptureOptionsButton, choice);
    }
}
