using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed class UrlPreview : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<UrlPreview, string?>(nameof(Text));

    private readonly SelectableTextBlock preview = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button expand;

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public int MaxLines { get => preview.MaxLines; set => preview.MaxLines = value; }
    public TextWrapping TextWrapping { get => preview.TextWrapping; set => preview.TextWrapping = value; }

    public UrlPreview()
    {
        Classes.Add("urlPreview");
        TextWrapping = TextWrapping.Wrap;
        MaxLines = 4;
        AutomationProperties.SetName(preview, "URL");
        expand = Button("Развернуть", OpenFull);
        expand.Classes.Add("urlExpand");
        expand.VerticalAlignment = VerticalAlignment.Bottom;
        expand.IsVisible = false;
        AutomationProperties.SetName(expand, "Показать полный URL");
        var panel = new Grid { ColumnDefinitions = new("*,Auto") };
        Grid.SetColumn(expand, 1);
        panel.Children.Add(preview);
        panel.Children.Add(expand);
        Content = panel;
        var show = new MenuItem { Header = "Показать полный URL" };
        var copy = new MenuItem { Header = "Копировать URL" };
        show.Click += (_, _) => OpenFull();
        copy.Click += async (_, _) => await CopyUrl();
        ContextMenu = new ContextMenu { Items = { show, copy } };
    }

    private async void OpenFull()
    {
        if (Text is { Length: > 0 } url && TopLevel.GetTopLevel(this) is Window owner)
            await ShowFull(owner, url);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Test the whole width first so a previously visible button cannot cause its own overflow.
        preview.Measure(availableSize);
        expand.IsVisible = preview.TextLayout.TextLines.Any(line => line.HasCollapsed);
        return base.MeasureOverride(availableSize);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            preview.Text = Text;
            InvalidateMeasure();
            ToolTip.SetTip(preview, string.IsNullOrEmpty(Text) ? null : new TextBlock
            {
                Text = Text, MaxWidth = 640, MaxLines = 8, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
    }

    private async Task CopyUrl()
    {
        if (Text is { Length: > 0 } url && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(url);
    }

    internal static async Task ShowFull(Window owner, string url)
    {
        var field = Input(url, "Полный URL");
        field.IsReadOnly = true;
        field.AcceptsReturn = true;
        field.TextWrapping = TextWrapping.Wrap;
        field.VerticalContentAlignment = VerticalAlignment.Top;
        ScrollViewer.SetVerticalScrollBarVisibility(field, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(field, ScrollBarVisibility.Disabled);
        var window = new Window
        {
            Title = "Полный URL", Width = 720, Height = 250, MinWidth = 340, MinHeight = 170,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 10, Margin = new Thickness(14) };
        panel.Children.Add(field);
        var buttons = Row(Button("Копировать URL", async () =>
        {
            if (window.Clipboard is { } clipboard) await clipboard.SetTextAsync(url);
        }, icon: "Copy"), Button("Закрыть", window.Close));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Add(panel, buttons, 1);
        window.Content = panel;
        await WindowChrome.ShowDialog(window, owner);
    }
}
