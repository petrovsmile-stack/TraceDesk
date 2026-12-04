using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed class UrlPreview : SelectableTextBlock
{
    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    public UrlPreview()
    {
        Classes.Add("urlPreview");
        TextWrapping = TextWrapping.Wrap;
        TextTrimming = TextTrimming.CharacterEllipsis;
        MaxLines = 4;
        Focusable = true;
        AutomationProperties.SetName(this, "URL");
        var show = new MenuItem { Header = "Показать полный URL" };
        var copy = new MenuItem { Header = "Копировать URL" };
        show.Click += async (_, _) =>
        {
            if (Text is { Length: > 0 } url && TopLevel.GetTopLevel(this) is Window owner)
                await ShowFull(owner, url);
        };
        copy.Click += async (_, _) => await CopyUrl();
        ContextMenu = new ContextMenu { Items = { show, copy } };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
            ToolTip.SetTip(this, string.IsNullOrEmpty(Text) ? null : new TextBlock
            {
                Text = Text, MaxWidth = 640, MaxLines = 8, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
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
        await window.ShowDialog(owner);
    }
}
