using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public enum IconKind
{
    None, Play, Stop, Connect, Disconnect, Restore, NewRequest, Tools, Settings, Columns,
    Filter, Collapse, Expand, Export, Clear, LayoutRight, LayoutBottom, Search, Copy,
    Save, Edit, Send, Check, Close, Pause, Script, Map, Lock, Unlock, Transform, Folder, Add, More,
    ArrowUp, ArrowDown, Eye, EyeOff, Minimize, Maximize, RestoreSize, ChevronDown,
    Import, Palette, Wrap, Compare, Keyboard, Hosts, Pin, Comment, Cut, Paste, Help, ClearFilter, Clock, File
}

/// <summary>Monochrome 24-unit stroke icons. Buttons retain their original content and automation names.</summary>
public sealed class IconGlyph : FrameworkElement
{
    private static readonly Dictionary<IconKind, Geometry> Shapes = new();

    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        nameof(Kind), typeof(IconKind), typeof(IconGlyph), new FrameworkPropertyMetadata(IconKind.None, KindChanged));
    public static readonly DependencyProperty IconOnlyProperty = DependencyProperty.RegisterAttached(
        "IconOnly", typeof(bool), typeof(IconGlyph), new FrameworkPropertyMetadata(false));
    public static IconKind GetKind(DependencyObject target) => (IconKind)target.GetValue(KindProperty);
    public static void SetKind(DependencyObject target, IconKind value) => target.SetValue(KindProperty, value);
    public static bool GetIconOnly(DependencyObject target) => (bool)target.GetValue(IconOnlyProperty);
    public static void SetIconOnly(DependencyObject target, bool value) => target.SetValue(IconOnlyProperty, value);
    public IconKind Kind { get => GetKind(this); set => SetKind(this, value); }

    static IconGlyph()
    {
        TextElement.ForegroundProperty.OverrideMetadata(typeof(IconGlyph), new FrameworkPropertyMetadata(
            Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

        foreach (var kind in Enum.GetValues<IconKind>())
        {
            if (ToolbarIcons.Paths.TryGetValue(kind.ToString(), out var path))
                Shapes.Add(kind, Shape(path));
        }
    }

    public IconGlyph()
    {
        Width = Height = 16;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
        Visibility = Visibility.Collapsed;
    }

    private static void KindChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var kind = (IconKind)args.NewValue;
        if (target is IconGlyph glyph)
        {
            glyph.Visibility = kind == IconKind.None ? Visibility.Collapsed : Visibility.Visible;
            glyph.InvalidateVisual();
        }
        else if (target is MenuItem menu)
        {
            menu.Icon = kind == IconKind.None ? null : new IconGlyph { Kind = kind };
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!Shapes.TryGetValue(Kind, out var shape)) return;
        var pen = new Pen(TextElement.GetForeground(this), 1.8) { StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.PushTransform(new ScaleTransform(ActualWidth / 24, ActualHeight / 24));
        dc.DrawGeometry(null, pen, shape);
        dc.Pop();
    }

    private static Geometry Shape(string path)
    {
        var result = Geometry.Parse(path);
        result.Freeze();
        return result;
    }
}
