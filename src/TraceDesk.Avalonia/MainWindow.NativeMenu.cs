using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Windows.Input;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    internal NativeMenu CreateNativeCaptionMenu() => CreateNativeMenu(CaptionMenu.Items);

    private static NativeMenu CreateNativeMenu(ItemCollection items)
    {
        var menu = new NativeMenu();
        foreach (var item in items)
        {
            if (item is Separator)
            {
                menu.Add(new NativeMenuItemSeparator());
                continue;
            }

            if (item is not MenuItem source) continue;

            var native = new NativeMenuItem
            {
                Gesture = source.InputGesture,
                ToggleType = (NativeMenuItemToggleType)source.ToggleType
            };
            if (source.Name is nameof(HostPanelMenu) or nameof(HostCountsMenu))
                native.Bind(NativeMenuItem.HeaderProperty,
                    source.GetObservable(AutomationProperties.HelpTextProperty, state => $"{source.Header} · {state}"));
            else
                native.Bind(NativeMenuItem.HeaderProperty,
                    source.GetObservable(MenuItem.HeaderProperty, header => (header as string)?.TrimStart('_')));
            native.Bind(NativeMenuItem.IsCheckedProperty, source.GetObservable(MenuItem.IsCheckedProperty));

            if (source.Items.Count > 0)
            {
                native.Menu = CreateNativeMenu(source.Items);
                native.Bind(NativeMenuItem.IsEnabledProperty, source.GetObservable(MenuItem.IsEffectivelyEnabledProperty));
            }
            else
                native.Command = new CaptionMenuCommand(source);

            menu.Add(native);
        }

        return menu;
    }

    private sealed class CaptionMenuCommand : ICommand
    {
        private readonly MenuItem item;

        public CaptionMenuCommand(MenuItem item)
        {
            this.item = item;
            item.PropertyChanged += (_, change) =>
            {
                if (change.Property == MenuItem.IsEffectivelyEnabledProperty)
                    CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            };
        }

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => item.IsEffectivelyEnabled;

        public void Execute(object? parameter)
        {
            if (CanExecute(parameter)) item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
    }
}
