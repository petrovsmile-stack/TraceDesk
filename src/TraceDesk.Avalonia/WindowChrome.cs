using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class WindowChrome : Grid
{
    private const double CaptionHeight = 32;
    internal LayoutTransformControl Body { get; }

    internal static void Show(Window window, Window owner, string icon = "Wave")
    {
        Attach(window, icon);
        window.Show(owner);
    }

    internal static Task ShowDialog(Window window, Window owner, string icon = "Wave") =>
        ShowDialog<object?>(window, owner, icon);

    internal static Task<TResult> ShowDialog<TResult>(Window window, Window owner, string icon = "Wave")
    {
        Attach(window, icon);
        return window.ShowDialog<TResult>(owner);
    }

    internal static void Attach(Window window, string icon)
    {
        if (!OperatingSystem.IsWindows() || window.Content is not Control content || content is WindowChrome) return;
        window.Content = null;
        window.Content = new WindowChrome(window, content, icon);
        window.ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
        window.ExtendClientAreaTitleBarHeightHint = CaptionHeight;
        window.ExtendClientAreaToDecorationsHint = true;
    }

    private WindowChrome(Window window, Control content, string icon)
    {
        RowDefinitions = new("Auto,*");
        Body = new LayoutTransformControl { Child = content };
        Add(this, CreateCaption(window, icon), 0);
        Add(this, Body, 1);
    }

    private static Border CreateCaption(Window window, string icon)
    {
        var glyph = new IconGlyph { Kind = icon };
        glyph.Bind(IconGlyph.ForegroundProperty, new DynamicResourceExtension("Muted"));
        var title = new TextBlock
        {
            Classes = { "windowCaptionTitle" }, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        title.Bind(TextBlock.TextProperty, window.GetObservable(Window.TitleProperty));
        var heading = new Grid
        {
            ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8, Margin = new Thickness(18, 0, 0, 0),
            IsHitTestVisible = false
        };
        Add(heading, glyph, 0);
        Add(heading, title, 0, 1);
        var dragArea = new Border { Background = Brushes.Transparent, Child = heading };

        bool IsMaximized() => window.WindowState == WindowState.Maximized;
        bool CanToggleSize() => IsMaximized() || (window.CanResize && window.CanMaximize);
        void ToggleSize()
        {
            if (CanToggleSize()) window.WindowState = IsMaximized() ? WindowState.Normal : WindowState.Maximized;
        }
        dragArea.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(window).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            if (e.ClickCount == 2) ToggleSize();
            else window.BeginMoveDrag(e);
            e.Handled = true;
        };

        var minimize = CaptionAction("Minimize", "Свернуть окно", () => window.WindowState = WindowState.Minimized);
        minimize.Bind(IsEnabledProperty, window.GetObservable(Window.CanMinimizeProperty));
        var maximize = CaptionAction("Maximize", "Развернуть окно", ToggleSize);
        var close = CaptionAction("Close", "Закрыть окно", () => window.Close());
        close.Classes.Add("captionClose");
        void UpdateMaximize()
        {
            ((IconGlyph)maximize.Content!).Kind = IsMaximized() ? "RestoreSize" : "Maximize";
            maximize.IsEnabled = CanToggleSize();
            SetActionLabel(maximize, IsMaximized() ? "Восстановить размер окна" : "Развернуть окно");
        }
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty || e.Property == Window.CanResizeProperty || e.Property == Window.CanMaximizeProperty)
                UpdateMaximize();
        };
        UpdateMaximize();

        var row = new Grid { ColumnDefinitions = new("*,Auto") };
        var actions = Row(minimize, maximize, close);
        actions.Spacing = 0;
        Add(row, dragArea, 0);
        Add(row, actions, 0, 1);
        var caption = new Border { Name = "WindowCaption", Height = CaptionHeight, Classes = { "windowCaption" }, Child = row };
        caption.Bind(IsVisibleProperty, window.GetObservable(Window.IsExtendedIntoWindowDecorationsProperty));
        return caption;
    }

    private static Button CaptionAction(string icon, string label, Action click)
    {
        var button = new Button
        {
            Content = new IconGlyph { Kind = icon, Width = 13, Height = 13 }, Classes = { "captionAction" }, MinHeight = 0
        };
        SetActionLabel(button, label);
        button.Click += (_, _) => click();
        return button;
    }

    private static void SetActionLabel(Button button, string label)
    {
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
    }
}
