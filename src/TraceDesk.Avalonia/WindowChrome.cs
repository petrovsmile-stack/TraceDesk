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

internal sealed class WindowChrome : Border
{
    private const double CaptionHeight = 32;
    private const double WindowRadius = 9;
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
        Attach(window, icon, modal: true);
        return ModalScrim.ShowAsync(owner, () => window.ShowDialog<TResult>(owner));
    }

    internal static void Attach(Window window, string icon = "Wave", bool modal = false)
    {
        if ((!modal && !OperatingSystem.IsWindows()) || window.Content is not Control content || content is WindowChrome) return;
        if (modal)
        {
            window.CanMinimize = window.CanMaximize = false;
            // Windows keeps its native resize edges when the client area extends over the frame.
            if (!OperatingSystem.IsWindows()) window.SystemDecorations = SystemDecorations.None;
        }
        window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        window.Background = Brushes.Transparent;
        window.Bind(TopLevel.TransparencyBackgroundFallbackProperty, new DynamicResourceExtension("Canvas"));
        window.Content = null;
        window.Content = new WindowChrome(window, content, icon, modal);
        window.ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
        if (window is not MainWindow) window.ExtendClientAreaTitleBarHeightHint = CaptionHeight;
        window.ExtendClientAreaToDecorationsHint = true;
    }

    private WindowChrome(Window window, Control content, string icon, bool modal)
    {
        ClipToBounds = true;
        this.Bind(BackgroundProperty, new DynamicResourceExtension("Canvas"));
        // Clip the caption and body to the inner edge so their fills cannot cover the rounded stroke.
        var inner = !modal && window is not MainWindow ? new Border { ClipToBounds = true } : null;
        if (inner != null) this.Bind(BorderBrushProperty, new DynamicResourceExtension("InputLine"));
        void UpdateCorners()
        {
            bool normal = window.WindowState == WindowState.Normal;
            CornerRadius = normal ? new(WindowRadius) : default;
            if (inner != null)
            {
                BorderThickness = normal ? new Thickness(1) : default;
                inner.CornerRadius = new CornerRadius(CornerRadius.TopLeft - BorderThickness.Left);
            }
        }
        UpdateCorners();
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty) UpdateCorners();
        };
        Body = new LayoutTransformControl { Child = content };
        if (window is MainWindow)
        {
            Child = Body; // The main caption includes the application menu and scales with it.
            return;
        }
        var layout = new Grid { RowDefinitions = new("Auto,*") };
        Add(layout, CreateCaption(window, icon, modal), 0);
        Add(layout, Body, 1);
        if (inner == null) Child = layout;
        else
        {
            inner.Child = layout;
            Child = inner;
        }
    }

    private static Border CreateCaption(Window window, string icon, bool modal)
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

        dragArea.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(window).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            if (e.ClickCount == 2 && !modal) ToggleSize();
            else window.BeginMoveDrag(e);
            e.Handled = true;
        };

        var actions = Row();
        actions.Spacing = 0;
        if (!modal) AddSizeActions();
        var close = CaptionAction("Close", "Закрыть окно", () => window.Close());
        close.Classes.Add("captionClose");
        actions.Children.Add(close);
        var row = new Grid { ColumnDefinitions = new("*,Auto") };
        Add(row, dragArea, 0);
        Add(row, actions, 0, 1);
        var caption = new Border { Name = "WindowCaption", Height = CaptionHeight, Classes = { "windowCaption" }, Child = row };
        if (!modal) caption.Bind(IsVisibleProperty, window.GetObservable(Window.IsExtendedIntoWindowDecorationsProperty));
        return caption;

        bool IsMaximized() => window.WindowState == WindowState.Maximized;
        bool CanToggleSize() => IsMaximized() || (window.CanResize && window.CanMaximize);
        void ToggleSize()
        {
            if (CanToggleSize()) window.WindowState = IsMaximized() ? WindowState.Normal : WindowState.Maximized;
        }

        void AddSizeActions()
        {
            var minimize = CaptionAction("Minimize", "Свернуть окно", () => window.WindowState = WindowState.Minimized);
            minimize.Bind(IsEnabledProperty, window.GetObservable(Window.CanMinimizeProperty));
            var maximize = CaptionAction("Maximize", "Развернуть окно", ToggleSize);
            actions.Children.Add(minimize);
            actions.Children.Add(maximize);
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
        }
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
