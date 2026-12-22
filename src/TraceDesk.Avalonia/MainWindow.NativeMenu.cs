using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.Windows.Input;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    internal NativeMenu CreateNativeCaptionMenu() =>
        CreateNativeMenu(CaptionMenu.Items.Where(item => item != SettingsMenu));

    internal NativeMenuItem CreateNativeSettingsItem()
    {
        var item = new NativeMenuItem("Настройки");
        item.Bind(NativeMenuItem.GestureProperty, SettingsMenu.GetObservable(MenuItem.InputGestureProperty));
        item.Click += (_, _) =>
        {
            if (IsActive) OpenSettings(null, new RoutedEventArgs());
        };
        return item;
    }

    private static NativeMenu CreateNativeMenu(IEnumerable<object?> items)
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
                ToggleType = (NativeMenuItemToggleType)source.ToggleType
            };
            native.Bind(NativeMenuItem.GestureProperty, source.GetObservable(MenuItem.InputGestureProperty));
            native.Bind(NativeMenuItem.HeaderProperty,
                source.GetObservable(MenuItem.HeaderProperty, header => (header as string)?.TrimStart('_')));
            native.Bind(NativeMenuItem.IsCheckedProperty, source.GetObservable(MenuItem.IsCheckedProperty));
            if (source.Name is nameof(WrapMenu) or nameof(CacheMenu))
            {
                // Native menus take bitmaps. Cache both actions for each style as it is used.
                var icons = new Dictionary<(string, IconStyle), Bitmap>();
                Bitmap ResolveIcon(string kind)
                {
                    var style = (IconStyle)Application.Current!.Resources["IconStyle"]!;
                    if (!icons.TryGetValue((kind, style), out var icon))
                        icons[(kind, style)] = icon = RenderMenuIcon(kind, style);
                    return icon;
                }
                native.Bind(NativeMenuItem.IconProperty, source.GetObservable(IconGlyph.MenuIconProperty, ResolveIcon));
                menu.Opening += (_, _) => native.SetCurrentValue(NativeMenuItem.IconProperty, ResolveIcon(IconGlyph.GetMenuIcon(source)));
            }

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

    private static Bitmap RenderMenuIcon(string kind, IconStyle style)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(16, 16));
        var icon = new IconGlyph { Kind = kind, IconStyle = style, Foreground = Brushes.Gray };
        icon.Measure(new Size(16, 16));
        icon.Arrange(new Rect(0, 0, 16, 16));
        bitmap.Render(icon);
        return bitmap;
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
