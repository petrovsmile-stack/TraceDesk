using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private ApiCatalogWindow? apiCatalogWindow;
    private bool openingApiCatalog;
    private Task<ApiCatalogStore>? apiCatalogStore;

    private Task<ApiCatalogStore> LoadApiCatalog()
    {
        if (apiCatalogStore?.IsFaulted == true) apiCatalogStore = null;
        return apiCatalogStore ??= Task.Run(() => new ApiCatalogStore(directory));
    }

    private async void OpenApiCatalog(object? sender, RoutedEventArgs e)
    {
        if (apiCatalogWindow != null) { apiCatalogWindow.Activate(); return; }
        if (openingApiCatalog || closing) return;
        openingApiCatalog = true;
        try
        {
            var store = await LoadApiCatalog();
            if (closing) return;
            var window = new ApiCatalogWindow(store);
            apiCatalogWindow = window;
            window.Closed += (_, _) => apiCatalogWindow = null;
            window.CatalogChanged += () =>
            {
                RefreshApiHints(Journal.SelectedItem as Exchange);
                apiEditorHints?.NotifyChanged();
            };
            WindowChrome.Show(window, sender is Control control && TopLevel.GetTopLevel(control) is Window parent ? parent : this, "Help");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { Feedback.Text = $"Не удалось открыть каталог API. {ex.Message}"; }
        finally { openingApiCatalog = false; }
    }
}
