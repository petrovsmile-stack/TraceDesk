using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TraceDesk.Desktop;

public enum IconKind
{
    None, Play, Stop, Connect, Disconnect, Restore, NewRequest, Tools, Settings, Columns,
    Filter, Collapse, Expand, Export, Clear, LayoutRight, LayoutBottom, Search, Copy,
    Save, Edit, Send, Check, Close, Pause, Script, Map, Lock, Unlock, Transform, Folder, Add, More,
    ArrowUp, ArrowDown, Eye, EyeOff, Minimize, Maximize, RestoreSize, ChevronDown,
    Import, Palette, Wrap, Compare, Keyboard, Hosts, Pin, Comment, Cut, Paste, Help, ClearFilter, Clock
}

/// <summary>Monochrome 24-unit stroke icons. Buttons retain their original content and automation names.</summary>
public sealed class IconGlyph : FrameworkElement
{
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

    private static readonly Dictionary<IconKind, Geometry> Shapes = new()
    {
        [IconKind.Play] = Shape("M7,4.5 L20,12 7,19.5 Z"),
        [IconKind.Stop] = Shape("M6,5.5 H18 Q18.5,5.5 18.5,6 V18 Q18.5,18.5 18,18.5 H6 Q5.5,18.5 5.5,18 V6 Z"),
        [IconKind.Connect] = Shape("M7,3 V8 M13,3 V8 M5,8 H15 V11 A5,5 0 0 1 5,11 Z M10,16 V18 A3,3 0 0 0 13,21 H17"),
        [IconKind.Disconnect] = Shape("M5,15 L9,19 M9,12 L12,15 M3,20 L6,17 M12,9 L15,12 M15,5 L19,9 M17,6 L21,2 M3,3 L21,21"),
        [IconKind.Restore] = Shape("M3,5 V10 H8 M3.5,10 A8,8 0 1 1 5,18 M12,8 V12 L15,14"),
        [IconKind.NewRequest] = Shape("M6,3 H14 L19,8 V20 H6 Z M14,3 V8 H19 M9,14 H16 M12.5,10.5 V17.5"),
        [IconKind.Tools] = Shape("M14,4 A5,5 0 0 0 9,10 L3.5,15.5 A3,3 0 0 0 8,20 L14,14 A5.5,5.5 0 0 0 20,7 L16,10 13,7 16,4 Z"),
        [IconKind.Settings] = Shape("M3,6 H9 M13,6 H21 M3,12 H15 M19,12 H21 M3,18 H6 M10,18 H21 M9,4 V8 H13 V4 Z M15,10 V14 H19 V10 Z M6,16 V20 H10 V16 Z"),
        [IconKind.Columns] = Shape("M3,4.5 H21 V19.5 H3 Z M9,4.5 V19.5 M15,4.5 V19.5"),
        [IconKind.Filter] = Shape("M3,4.5 H21 L14,12.5 V18 L10,20 V12.5 Z"),
        [IconKind.ClearFilter] = Shape("M2,4 H20 L12,12 V17 L8,19 V12 Z M16,15 L22,21 M22,15 L16,21"),
        [IconKind.Clock] = Shape("M12,3 A9,9 0 1 1 12,21 A9,9 0 1 1 12,3 Z M12,6 V12 L16,14"),
        [IconKind.Collapse] = Shape("M4,4 V20 M16,6 L10,12 16,18"),
        [IconKind.Expand] = Shape("M4,4 V20 M10,6 L16,12 10,18"),
        [IconKind.Export] = Shape("M12,15 V3 M7.5,7.5 L12,3 16.5,7.5 M4,13 V20 H20 V13"),
        [IconKind.Clear] = Shape("M3.5,6.5 H20.5 M9,6 V3.5 H15 V6 M6,7 L7,20 H17 L18,7 M10,10 V17 M14,10 V17"),
        [IconKind.LayoutRight] = Shape("M3,4.5 H21 V19.5 H3 Z M14,4.5 V19.5"),
        [IconKind.LayoutBottom] = Shape("M3,4.5 H21 V19.5 H3 Z M3,13 H21"),
        [IconKind.Search] = Shape("M16.5,10 A6.5,6.5 0 1 1 3.5,10 A6.5,6.5 0 1 1 16.5,10 M14.8,14.8 L21,21"),
        [IconKind.Copy] = Shape("M8,7 H20 V21 H8 Z M5,17 H3.5 V3 H15 V4.5"),
        [IconKind.Save] = Shape("M4,3.5 H17 L20.5,7 V20.5 H4 Z M8,4 V9 H16 V4 M8,20 V14 H16 V20"),
        [IconKind.Edit] = Shape("M4,20 L5,15 16.5,3.5 20.5,7.5 9,19 Z M14,6 L18,10"),
        [IconKind.Send] = Shape("M3,10 L21,3 16,21 11,14 Z M11,14 L21,3"),
        [IconKind.Check] = Shape("M4,12 L9.5,17.5 20,6.5"),
        [IconKind.Close] = Shape("M6,6 L18,18 M18,6 L6,18"),
        [IconKind.ArrowUp] = Shape("M12,20 V4 M5,11 L12,4 19,11"),
        [IconKind.Minimize] = Shape("M5,12 H19"),
        [IconKind.Maximize] = Shape("M5,5 H19 V19 H5 Z"),
        [IconKind.RestoreSize] = Shape("M8,5 H19 V16 H16 M5,8 H16 V19 H5 Z"),
        [IconKind.ArrowDown] = Shape("M12,4 V20 M5,13 L12,20 19,13"),
        [IconKind.ChevronDown] = Shape("M5,9 L12,16 19,9"),
        [IconKind.Help] = Shape("M12,2 A10,10 0 1 1 12,22 A10,10 0 1 1 12,2 M9,9 A3,3 0 1 1 14,11.3 Q12,12.4 12,14 M12,17 V17.5"),
        [IconKind.Import] = Shape("M12,3 V15 M7,10 L12,15 17,10 M4,15 V21 H20 V15"),
        [IconKind.Palette] = Shape("M12,3 C6,3 3,7 3,12 C3,18 7,21 12,21 Q15,21 14,18 Q12,15 16,15 H18 C24,15 21,3 12,3 Z M7,10 h1 M10,7 h1 M15,7 h1 M18,10 h1"),
        [IconKind.Wrap] = Shape("M3,6 H20 M3,11 H16 A4,4 0 0 1 16,19 H11 M14,16 L11,19 14,22 M3,16 H7"),
        [IconKind.Compare] = Shape("M3,5 H20 M16,2 L20,5 16,8 M21,18 H4 M8,15 L4,18 8,21"),
        [IconKind.Keyboard] = Shape("M2,5 H22 V19 H2 Z M5,9 h1 M9,9 h1 M13,9 h1 M17,9 h1 M5,12 h1 M9,12 h1 M13,12 h1 M17,12 h1 M7,16 H17"),
        [IconKind.Hosts] = Shape("M8,3 H16 V8 H8 Z M12,8 V12 M5,16 V12 H19 V16 M2,16 H8 V21 H2 Z M16,16 H22 V21 H16 Z"),
        [IconKind.Pin] = Shape("M9,3 H19 L17,6 V11 L20,14 H7 L10,11 V6 Z M13.5,14 L10,21"),
        [IconKind.Comment] = Shape("M3,4 H21 V17 H10 L5,21 V17 H3 Z M7,9 H17 M7,12 H14"),
        [IconKind.Cut] = Shape("M3,17 A3,3 0 1 1 9,17 A3,3 0 1 1 3,17 M14,17 A3,3 0 1 1 20,17 A3,3 0 1 1 14,17 M8,15 L18,3 M15,15 L5,3"),
        [IconKind.Paste] = Shape("M8,5 H5 V21 H19 V5 H16 M9,3 H15 V7 H9 Z M8,12 H16 M8,16 H15"),
        [IconKind.Eye] = Shape("M2,12 Q12,-1 22,12 Q12,25 2,12 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12"),
        [IconKind.EyeOff] = Shape("M3,3 L21,21 M2,12 Q4,9 6,8 M9,6 Q16,3 22,12 Q20,15 18,16 M15,18 Q8,21 2,12"),
        [IconKind.Pause] = Shape("M6,4.5 H9.5 V19.5 H6 Z M14.5,4.5 H18 V19.5 H14.5 Z"),
        [IconKind.Script] = Shape("M8,7 L3,12 8,17 M16,7 L21,12 16,17 M14,4 L10,20"),
        [IconKind.Map] = Shape("M3,6 H15 L12,3 M15,6 L12,9 M21,18 H9 L12,15 M9,18 L12,21 M4,11 V17 H7 M20,13 V7 H17"),
        [IconKind.Unlock] = Shape("M5,10 H19 V20 H5 Z M8,10 V7 A4,4 0 0 1 16,6 M12,14 V16"),
        [IconKind.Lock] = Shape("M5,10 H19 V20 H5 Z M8,10 V7 A4,4 0 0 1 16,7 V10 M12,14 V16"),
        [IconKind.Transform] = Shape("M5,5 H10 V10 H5 Z M14,14 H19 V19 H14 Z M14,6 H18 V10 M10,18 H6 V14"),
        [IconKind.Folder] = Shape("M3,7 V5 H10 L12,7 H21 V19 H3 Z"),
        [IconKind.Add] = Shape("M12,4 V20 M4,12 H20"),
        [IconKind.More] = Shape("M4.5,12 h1 M11.5,12 h1 M18.5,12 h1")
    };
}
