using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private ApiEditorHintContext? apiEditorHints;

    private void StartApiHints()
    {
        ApiHintsToggle.IsChecked = journalConfig.ApiHintsEnabled;
        ApiHintsToggle.IsCheckedChanged += (_, _) =>
        {
            journalConfig = journalConfig with { ApiHintsEnabled = ApiHintsToggle.IsChecked == true };
            SaveJournalConfiguration();
            RefreshApiHints(Journal.SelectedItem as Exchange);
        };
    }

    private ApiEditorHintContext ApiHintsForEditor() => apiEditorHints ??= new(LoadApiCatalog,
        source => OpenApiCatalog(source, new RoutedEventArgs()));

    private async void RefreshApiHints(Exchange? entry)
    {
        SetApiHintsStatus(null);
        if (!journalConfig.ApiHintsEnabled || entry == null || entry.IsTlsFailure)
        {
            RequestInspector.SetApiHints(null);
            ResponseInspector.SetApiHints(null);
            return;
        }
        try
        {
            var loading = LoadApiCatalog();
            if (!loading.IsCompletedSuccessfully)
            {
                RequestInspector.SetApiHints(null);
                ResponseInspector.SetApiHints(null);
            }
            var store = await loading;
            if (closing || !ReferenceEquals(entry, Journal.SelectedItem) || !journalConfig.ApiHintsEnabled) return;
            var match = ApiCatalogMatcher.Find(store.Documents, entry.Request.Method, entry.Request.Url);
            RequestInspector.SetApiHints(ApiCatalogMatcher.Body(match.Method, response: false, 0, ApiHintsText.ContentType(entry.Request.Headers)));
            ResponseInspector.SetApiHints(ApiCatalogMatcher.Body(match.Method, response: true, entry.Response.Status, ApiHintsText.ContentType(entry.Response.Headers)));
            SetApiHintsStatus(ApiHintsText.Warning(match));
        }
        catch (JournalEntryExpiredException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            if (closing || !ReferenceEquals(entry, Journal.SelectedItem) || !journalConfig.ApiHintsEnabled) return;
            SetApiHintsStatus($"Не удалось загрузить описания API. {ex.Message}");
        }
    }

    private void SetApiHintsStatus(string? warning)
    {
        ToolTip.SetTip(ApiHintsToggle, warning == null ? "Подсказки API" : $"Подсказки API\n{warning}");
        AutomationProperties.SetHelpText(ApiHintsToggle, warning ?? "");
    }
}
