using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal partial class BugReportWindow : Window
{
    private readonly string version;
    private readonly bool captureRunning;
    private readonly TimingMode timingMode;
    private bool saving;

    public BugReportWindow() : this("", false, TimingMode.Off) { }

    internal BugReportWindow(string version, bool captureRunning, TimingMode timingMode)
    {
        this.version = version;
        this.captureRunning = captureRunning;
        this.timingMode = timingMode;
        InitializeComponent();
        Description.TextChanged += (_, _) => Refresh();
        RuntimeInfo.IsCheckedChanged += (_, _) => Refresh();
        CaptureInfo.IsCheckedChanged += (_, _) => Refresh();
        Closing += (_, args) => args.Cancel = saving;
        Opened += (_, _) => Description.Focus();
        Refresh();
    }

    private void Refresh()
    {
        var markdown = new StringBuilder("# Отчёт об ошибке TraceDesk").AppendLine().AppendLine()
            .AppendLine($"Версия TraceDesk — {version}")
            .AppendLine($"ОС — {RuntimeInformation.OSDescription}");
        if (RuntimeInfo.IsChecked == true)
            markdown.AppendLine($"Среда — {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}");
        if (CaptureInfo.IsChecked == true)
        {
            markdown.AppendLine($"Захват — {(captureRunning ? "включён" : "остановлен")}");
            string mode = timingMode switch { TimingMode.Basic => "базовые", TimingMode.Diagnostic => "диагностика соединений", _ => "выключены" };
            markdown.AppendLine($"Тайминги — {mode}");
        }
        markdown.AppendLine().AppendLine("## Описание").AppendLine().Append(Description.Text);
        Preview.Text = markdown.ToString();
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    private async void Save(object? sender, RoutedEventArgs e)
    {
        if (saving) return;
        string? savedPath = null;
        saving = true;
        IsEnabled = false;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Сохранить отчёт об ошибке", SuggestedFileName = "tracedesk-report.md", DefaultExtension = "md",
                FileTypeChoices = [new FilePickerFileType("Markdown") { Patterns = ["*.md"] }]
            });
            if (file != null)
                savedPath = await SavePreview(file.TryGetLocalPath() ?? throw new IOException("Выберите локальный файл."));
        }
        catch (Exception ex) { ShowError(ex); }
        finally { saving = false; IsEnabled = true; }
        if (savedPath != null) Close(savedPath);
    }

    internal async Task<string?> SavePreview(string path)
    {
        var text = Preview.Text ?? "";
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            try
            {
                await File.WriteAllTextAsync(temporary, text, new UTF8Encoding(false));
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
            ErrorText.IsVisible = false;
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError(ex);
            return null;
        }
    }

    private void ShowError(Exception ex)
    {
        ErrorText.Text = "Не удалось сохранить отчёт. " + ex.Message;
        ErrorText.IsVisible = true;
    }
}
