using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class IconGlyph : Control
{
    private static readonly IReadOnlyDictionary<string, Geometry> Shapes = ToolbarIcons.Paths.ToDictionary(
        pair => pair.Key, pair => Geometry.Parse(pair.Value), StringComparer.Ordinal);

    public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<IconGlyph, string>(nameof(Kind), "");
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TemplatedControl.ForegroundProperty.AddOwner<IconGlyph>();
    public static readonly StyledProperty<double> StrokeThicknessProperty = AvaloniaProperty.Register<IconGlyph, double>(nameof(StrokeThickness), 1.8);
    public static readonly AttachedProperty<string> MenuIconProperty =
        AvaloniaProperty.RegisterAttached<IconGlyph, MenuItem, string>("MenuIcon", "");

    static IconGlyph()
    {
        WidthProperty.OverrideDefaultValue<IconGlyph>(16);
        HeightProperty.OverrideDefaultValue<IconGlyph>(16);
        VerticalAlignmentProperty.OverrideDefaultValue<IconGlyph>(global::Avalonia.Layout.VerticalAlignment.Center);
        IsHitTestVisibleProperty.OverrideDefaultValue<IconGlyph>(false);
        AffectsRender<IconGlyph>(KindProperty, ForegroundProperty, StrokeThicknessProperty);
        MenuIconProperty.Changed.AddClassHandler<MenuItem>((item, _) =>
        {
            string kind = GetMenuIcon(item);
            item.Icon = kind.Length == 0 ? null : new IconGlyph { Kind = kind };
        });
    }

    public string Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double StrokeThickness { get => GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public static string GetMenuIcon(MenuItem item) => item.GetValue(MenuIconProperty);
    public static void SetMenuIcon(MenuItem item, string kind) => item.SetValue(MenuIconProperty, kind);

    public override void Render(DrawingContext context)
    {
        if (!Shapes.TryGetValue(Kind, out var shape) || Foreground is not { } foreground) return;
        using var scale = context.PushTransform(Matrix.CreateScale(Bounds.Width / 24, Bounds.Height / 24));
        context.DrawGeometry(null, new Pen(foreground, StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), shape);
    }
}
