using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace TraceDesk.Avalonia;

internal static class IconArtwork
{
    private sealed record PaletteEntry(string Light, string Dark);
    private sealed record PathLayer(string Path, double Stroke = 0, double Opacity = 1, string? Ink = null);
    private sealed record Catalog(Dictionary<string, PaletteEntry> Palette,
        Dictionary<string, Dictionary<IconStyle, PathLayer[]>> Icons);

    private sealed record Paint(IBrush Light, IBrush Dark);
    private sealed record Layer(Geometry Shape, double Stroke, double Opacity, Paint? Paint);

    private static readonly Dictionary<(string, IconStyle), Layer[]> Art = Load();

    private static Dictionary<(string, IconStyle), Layer[]> Load()
    {
        using var stream = typeof(IconArtwork).Assembly.GetManifestResourceStream("TraceDesk.IconStyles")!;
        var catalog = JsonSerializer.Deserialize<Catalog>(stream, new JsonSerializerOptions
        {
            Converters = { new JsonStringEnumConverter<IconStyle>() }
        })!;
        var palette = catalog.Palette.ToDictionary(item => item.Key, item => new Paint(
            new ImmutableSolidColorBrush(Color.Parse(item.Value.Light)),
            new ImmutableSolidColorBrush(Color.Parse(item.Value.Dark))));
        var art = new Dictionary<(string, IconStyle), Layer[]>();
        foreach (var (kind, styles) in catalog.Icons)
        foreach (var (style, paths) in styles)
        {
            var layers = new List<Layer>(paths.Length);
            foreach (var path in paths)
            {
                var shape = Geometry.Parse(path.Path);
                if (path.Ink == "cut")
                {
                    // Punch through all previous layers so holes reveal the actual button background.
                    var hole = Area(shape, path.Stroke);
                    for (int i = 0; i < layers.Count; i++)
                    {
                        var layer = layers[i];
                        var clipped = new CombinedGeometry(GeometryCombineMode.Exclude, Area(layer.Shape, layer.Stroke), hole);
                        layers[i] = layer with { Shape = clipped, Stroke = 0 };
                    }
                }
                else
                    layers.Add(new(shape, path.Stroke, path.Opacity, path.Ink == null ? null : palette[path.Ink]));
            }
            art.Add((kind, style), layers.ToArray());
        }
        return art;
    }

    private static Pen Line(IBrush ink, double stroke) =>
        new(ink, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    private static Geometry Area(Geometry shape, double stroke) =>
        stroke == 0 ? shape : shape.GetWidenedGeometry(Line(Brushes.Black, stroke));

    internal static bool HasIcon(string kind, IconStyle style) => Art.ContainsKey((kind, style));

    internal static void Draw(DrawingContext context, string kind, IconStyle style, IBrush foreground, bool dark,
        double? stroke)
    {
        if (!Art.TryGetValue((kind, style), out var layers)) return;
        foreach (var layer in layers)
        {
            var ink = layer.Paint is not { } paint ? foreground : dark ? paint.Dark : paint.Light;
            using var opacity = layer.Opacity < 1 ? context.PushOpacity(layer.Opacity) : default;
            if (layer.Stroke > 0) context.DrawGeometry(null, Line(ink, stroke ?? layer.Stroke), layer.Shape);
            else context.DrawGeometry(ink, null, layer.Shape);
        }
    }
}
