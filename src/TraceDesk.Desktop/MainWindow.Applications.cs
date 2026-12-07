using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private readonly HashSet<JournalSource> selectedApplications = new(JournalSource.Comparer);

    private void RefreshApplications()
    {
        var sources = applicationCounts.Keys.Union(selectedApplications, JournalSource.Comparer)
            .OrderBy(source => source.Name.Length == 0).ThenBy(source => source.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var boxes = ApplicationChoices.Children.OfType<CheckBox>();
        if (boxes.Select(box => (JournalSource)box.Tag).SequenceEqual(sources, JournalSource.Comparer))
        {
            foreach (var box in boxes) box.IsChecked = selectedApplications.Contains((JournalSource)box.Tag);
            return;
        }
        ApplicationChoices.Children.Clear();
        ApplicationSection.Visibility = sources.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var source in sources)
        {
            var box = new CheckBox
            {
                Tag = source, Content = source.DisplayName,
                IsChecked = selectedApplications.Contains(source), Padding = new Thickness(4, 2, 2, 2),
                ToolTip = source.Name.Length == 0 ? "Для этих записей нет данных о приложении." : source.Name
            };
            if (source.IsFile)
            {
                var row = new DockPanel();
                row.Children.Add(new IconGlyph { Kind = IconKind.File, Width = 14, Height = 14, Margin = new Thickness(0, 0, 5, 0) });
                row.Children.Add(new TextBlock { Text = source.Name, TextTrimming = TextTrimming.CharacterEllipsis });
                box.Content = row;
                AutomationProperties.SetName(box, source.Name);
            }
            box.SetResourceReference(ForegroundProperty, "SideInk");
            box.Click += (_, _) =>
            {
                if (box.IsChecked == true) selectedApplications.Add(source);
                else selectedApplications.Remove(source);
                view.Refresh();
                RefreshApplications();
                UpdateJournalView();
                SavePreferences();
            };
            ApplicationChoices.Children.Add(box);
        }
    }
}
