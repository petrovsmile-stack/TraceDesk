using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private double expandedHostWidth = 190;
    private bool hostsCollapsed;
    private string HostLayoutPath => Path.Combine(directory, "hosts-layout.txt");

    private void LoadHostLayout()
    {
        try
        {
            if (!File.Exists(HostLayoutPath)) return;
            var values = File.ReadAllLines(HostLayoutPath);
            if (values.Length != 2 || !double.TryParse(values[1], CultureInfo.InvariantCulture, out var width)
                || !double.IsFinite(width)) return;
            expandedHostWidth = Math.Clamp(width, 136, 360);
            SetHostLayout(values[0] == "collapsed");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void SaveHostLayout()
    {
        try
        {
            File.WriteAllLines(HostLayoutPath, [hostsCollapsed ? "collapsed" : "expanded",
                expandedHostWidth.ToString(CultureInfo.InvariantCulture)]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Feedback.Text = $"Не удалось сохранить ширину панели хостов. {ex.Message}";
        }
    }

    private void SetHostLayout(bool collapse)
    {
        hostsCollapsed = collapse;
        NavigationWidth.MinWidth = collapse ? 34 : 136;
        NavigationWidth.Width = new GridLength(collapse ? 34 : expandedHostWidth);
        NavigationGripWidth.Width = new GridLength(collapse ? 0 : 4);
        HostSidebar.Visibility = HostGrip.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        HostRail.Visibility = collapse ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleHostsPanel(object sender, RoutedEventArgs e)
    {
        if (!hostsCollapsed) expandedHostWidth = Math.Clamp(NavigationWidth.ActualWidth, 136, 360);
        SetHostLayout(!hostsCollapsed);
        (hostsCollapsed ? ExpandHostsButton : CollapseHostsButton).Focus();
        SaveHostLayout();
    }

    private void HostWidthChanged(object sender, DragCompletedEventArgs e)
    {
        if (hostsCollapsed) return;
        expandedHostWidth = Math.Clamp(NavigationWidth.ActualWidth, 136, 360);
        SaveHostLayout();
    }
}
