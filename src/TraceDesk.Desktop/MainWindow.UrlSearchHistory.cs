using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private const int UrlHistoryLimit = 15;
    private string[] urlSearchHistory = [];

    private bool RememberUrlSearch()
    {
        string value = Search.Text.Trim();
        if (value.Length == 0 || urlSearchHistory.FirstOrDefault() == value) return false;
        urlSearchHistory = urlSearchHistory.Prepend(value).Distinct(StringComparer.OrdinalIgnoreCase).Take(UrlHistoryLimit).ToArray();
        return true;
    }

    private void UrlSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ApplyUrlSearch();
        if (RememberUrlSearch()) SavePreferences();
    }

    private void UrlSearchFocusLost(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (initialized && !closing && RememberUrlSearch()) SavePreferences();
    }

    private void OpenUrlSearchHistory(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = Search, Placement = PlacementMode.Bottom, MinWidth = Search.ActualWidth };
        if (urlSearchHistory.Length == 0) menu.Items.Add(new MenuItem { Header = "История поиска пуста", IsEnabled = false });
        foreach (var value in urlSearchHistory)
            AddMenu(menu, value.Replace("_", "__", StringComparison.Ordinal), () =>
            {
                Search.Text = value;
                Search.Focus();
                Search.SelectAll();
                ApplyUrlSearch();
                if (RememberUrlSearch()) SavePreferences();
            });
        UrlSearchHistory.ContextMenu = menu;
        menu.IsOpen = true;
    }
}
