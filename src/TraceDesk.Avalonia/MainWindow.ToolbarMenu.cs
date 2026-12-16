using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private void OpenToolbarMore(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        MenuItem Submenu(string label, string icon)
        {
            var group = new MenuItem { Header = label };
            IconGlyph.SetMenuIcon(group, icon);
            menu.Items.Add(group);
            return group;
        }

        if (!HostToggle.IsVisible)
            menu.Items.Add(Command((string)HostPanelMenu.Header!, () => ToggleSidebar(null, e), HostToggleIcon.Kind));
        if (!ReproductionStepsButton.IsVisible)
        {
            var steps = Submenu("Шаги воспроизведения", "Steps");
            steps.IsEnabled = ReproductionStepsButton.IsEnabled;
            AddReproductionStepCommands(steps.Items);
        }
        if (!JournalColorButton.IsVisible)
            menu.Items.Add(Command("Цвет строк журнала…", () => EditJournalColorRules(), icon: "Palette"));
        if (!JournalColorTogglesRegion.IsVisible && JournalColorTogglesButton.IsVisible)
        {
            var colors = Submenu("Быстрые переключатели подсветки", "Palette");
            foreach (var rule in journalConfig.RowColors.Rules)
            {
                string action = rule.Enabled ? "Приостановить" : "Включить";
                colors.Items.Add(Command($"{action} «{rule.Name}»", () =>
                {
                    if (ToggleJournalColorRule(rule.Id) is { } error) Feedback.Text = error;
                }, rule.Enabled ? "EyeOff" : "Eye"));
            }
        }
        if (!LayoutButton.IsVisible)
            menu.Items.Add(Command((string)LayoutMenu.Header!, () => ToggleLayout(null, e), LayoutIcon.Kind));
        if (!JournalModeButton.IsVisible)
            AddJournalModes(Submenu("Представление журнала", JournalModeIcon.Kind).Items);
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Command("Настроить панель…", OpenToolbarSettings, icon: "Settings"));
        FlyoutBase.SetAttachedFlyout(ToolbarMoreButton, menu);
        menu.ShowAt(ToolbarMoreButton);
    }
}
