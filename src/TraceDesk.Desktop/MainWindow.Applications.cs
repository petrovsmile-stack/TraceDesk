using System.Windows;
using System.Windows.Controls;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private readonly HashSet<string> selectedApplications = new(StringComparer.OrdinalIgnoreCase);

    private void RefreshApplications()
    {
        var names = applicationCounts.Keys.Union(selectedApplications, StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name.Length == 0).ThenBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        var boxes = ApplicationChoices.Children.OfType<CheckBox>();
        if (boxes.Select(box => (string)box.Tag).SequenceEqual(names, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var box in boxes) box.IsChecked = selectedApplications.Contains((string)box.Tag);
            return;
        }
        ApplicationChoices.Children.Clear();
        ApplicationSection.Visibility = names.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var name in names)
        {
            var box = new CheckBox
            {
                Tag = name, Content = name.Length == 0 ? "Источник неизвестен" : name,
                IsChecked = selectedApplications.Contains(name), Padding = new Thickness(4, 2, 2, 2),
                ToolTip = name.Length == 0 ? "Для этих записей нет данных о приложении." : name
            };
            box.SetResourceReference(ForegroundProperty, "SideInk");
            box.Click += (_, _) =>
            {
                if (box.IsChecked == true) selectedApplications.Add(name);
                else selectedApplications.Remove(name);
                view.Refresh();
                RefreshApplications();
                UpdateJournalView();
                SavePreferences();
            };
            ApplicationChoices.Children.Add(box);
        }
    }
}
