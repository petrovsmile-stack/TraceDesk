using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private sealed record FilterTagEntry(Border Chip, string Caption, string Hint, bool Enabled, Action Toggle, Action Remove, Action Edit);
    private readonly List<FilterTagEntry> filterTagEntries = [];

    private bool IsHiddenFilter(FilterTagEntry tag)
    {
        double left = FilterTagStrip.Offset.X;
        return tag.Chip.Bounds.Left < left - 0.5 || tag.Chip.Bounds.Right > left + FilterTagStrip.MaxWidth + 0.5;
    }

    private void UpdateFilterOverflow()
    {
        double width = FilterTagRegion.Bounds.Width;
        if (filterTagEntries.Count == 0 || FilterTags.DesiredSize.Width <= width + 0.5)
        {
            FilterTagStrip.MaxWidth = double.PositiveInfinity;
            FilterTagStrip.IsEnabled = true;
            HiddenFiltersButton.IsVisible = false;
            return;
        }

        // Reserve the counter before fitting whole chips. Keep the existing scroll range
        // for the wheel, dragging and navigating between chip actions with Tab.
        double available = width - Math.Max(HiddenFiltersButton.MinWidth + HiddenFiltersButton.Margin.Left,
            HiddenFiltersButton.DesiredSize.Width);
        double end = 0;
        foreach (var tag in filterTagEntries)
        {
            if (tag.Chip.Bounds.Right > available) break;
            end = tag.Chip.Bounds.Right;
        }
        FilterTagStrip.MaxWidth = end;
        FilterTagStrip.IsEnabled = end > 0;
        int hidden = filterTagEntries.Count(IsHiddenFilter);
        HiddenFiltersButton.IsVisible = hidden > 0;
        string count = $"+{hidden}";
        if (HiddenFiltersButton.Content as string == count) return;
        HiddenFiltersButton.Content = count;
        AutomationProperties.SetName(HiddenFiltersButton, $"Остальные условия ({hidden})");
    }

    private void OpenHiddenFilters(object? sender, RoutedEventArgs e)
    {
        var rows = new StackPanel { Spacing = 3, Width = 318 };
        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = new ScrollViewer
            {
                MaxHeight = 310, Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }
        };
        foreach (var entry in filterTagEntries.Where(IsHiddenFilter))
        {
            var name = Label(entry.Caption);
            name.TextWrapping = TextWrapping.Wrap;
            if (!entry.Enabled) name.TextDecorations = pausedFilterStrikethrough;
            var details = Note(entry.Hint);
            details.MaxLines = 2;
            details.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(details, entry.Hint);
            var content = new StackPanel { Background = Brushes.Transparent, Children = { name, details } };
            content.DoubleTapped += (_, args) =>
            {
                args.Handled = true;
                flyout.Hide();
                entry.Edit();
            };
            string action = entry.Enabled ? "Приостановить условие" : "Возобновить";
            var toggle = IconButton(entry.Enabled ? "Eye" : "EyeOff", action, () => Apply(entry.Toggle));
            AutomationProperties.SetName(toggle, $"{action} «{entry.Caption}» · {entry.Hint}");
            var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 4 };
            Add(row, toggle, 0);
            Add(row, content, 0, 1);
            Add(row, IconButton("Close", $"Убрать условие «{entry.Caption}»", () => Apply(entry.Remove)), 0, 2);
            rows.Children.Add(row);
        }
        if (rows.Children.Count == 0) return;
        FlyoutBase.SetAttachedFlyout(HiddenFiltersButton, flyout);
        flyout.ShowAt(HiddenFiltersButton);

        void Apply(Action change)
        {
            flyout.Hide();
            change();
            Dispatcher.UIThread.Post(() =>
            {
                if (IsActive) (HiddenFiltersButton.IsEffectivelyVisible ? HiddenFiltersButton : FilterButton).Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }
    }
}
