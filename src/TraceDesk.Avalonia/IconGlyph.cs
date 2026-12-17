using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Styling;

namespace TraceDesk.Avalonia;

// Values are persisted in journal-ui.json. Retired styles used 0 and 2.
public enum IconStyle { Outline = 1, Color = 3 }

public sealed class IconGlyph : Control
{
    public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<IconGlyph, string>(nameof(Kind), "");
    public static readonly StyledProperty<IconStyle> IconStyleProperty =
        AvaloniaProperty.Register<IconGlyph, IconStyle>(nameof(IconStyle), IconStyle.Outline);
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
        AffectsRender<IconGlyph>(KindProperty, IconStyleProperty, ForegroundProperty, StrokeThicknessProperty);
        MenuIconProperty.Changed.AddClassHandler<MenuItem>((item, _) =>
        {
            string kind = GetMenuIcon(item);
            item.Icon = kind.Length == 0 ? null : new IconGlyph { Kind = kind };
        });
    }

    public IconGlyph()
    {
        Bind(IconStyleProperty, this.GetResourceObservable("IconStyle"), BindingPriority.Style);
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public string Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public IconStyle IconStyle { get => GetValue(IconStyleProperty); set => SetValue(IconStyleProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double StrokeThickness { get => GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public static string GetMenuIcon(MenuItem item) => item.GetValue(MenuIconProperty);
    public static void SetMenuIcon(MenuItem item, string kind) => item.SetValue(MenuIconProperty, kind);

    public override void Render(DrawingContext context)
    {
        if (Foreground is not { } foreground) return;
        using var scale = context.PushTransform(Matrix.CreateScale(Bounds.Width / 24, Bounds.Height / 24));
        var style = IconStyle;
        // A primary button's caption and its icon must share the contrasting foreground.
        if (style == IconStyle.Color && Application.Current is { } app &&
            app.Resources.TryGetValue("OnAccent", out var onAccent) && ReferenceEquals(foreground, onAccent))
            style = IconStyle.Outline;

        IconArtwork.Draw(context, Kind, style, foreground, ActualThemeVariant == ThemeVariant.Dark,
            style == IconStyle.Outline && IsSet(StrokeThicknessProperty) ? StrokeThickness : null);
    }
}
