using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using TraceDesk.Core;
using TraceDesk.Desktop;

internal static partial class Program
{
    private static async Task CheckApplicationSources(string directory, IUserProxySettings settings)
    {
        Directory.CreateDirectory(directory);
        int port = AvailablePort();
        File.WriteAllText(Path.Combine(directory, "listener-port.txt"), port.ToString());
        var window = new MainWindow(directory, settings) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            Click(window.StartButton);
            await WaitUntil(() => window.StopButton.IsEnabled);
            using var client = new HttpClient(new HttpClientHandler { Proxy = new WebProxy("127.0.0.1", port) });
            await client.GetStringAsync(TraceSession.SampleUrl);
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "curl.exe"))
                { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "--disable", "--silent", "--fail", "--output", "NUL", "--max-time", "10",
                    "--noproxy", "", "--proxy", $"http://127.0.0.1:{port}", TraceSession.SampleUrl + "?client=curl" })
                start.ArgumentList.Add(arg);
            using var curl = Process.Start(start)!;
            await curl.WaitForExitAsync();
            CheckThat(curl.ExitCode == 0, "curl отправил локальный запрос");
            await WaitUntil(() => window.Journal.Items.Count == 2);
            using var self = Process.GetCurrentProcess();
            var apps = window.Journal.Items.Cast<Exchange>().Select(e => e.ClientApplication).ToHashSet(StringComparer.OrdinalIgnoreCase);
            CheckThat(apps.SetEquals(new[] { self.ProcessName, "curl" }), "оба клиентских процесса определены Windows");
            foreach (var size in new[] { (1060, 720), (780, 550) })
            {
                (window.Width, window.Height) = size;
                window.UpdateLayout();
                var lastHost = (ListBoxItem)window.Hosts.ItemContainerGenerator.ContainerFromIndex(window.Hosts.Items.Count - 1);
                var gap = window.ApplicationSection.TranslatePoint(new Point(), window).Y -
                    lastHost.TranslatePoint(new Point(0, lastHost.ActualHeight), window).Y;
                CheckThat(gap >= 0 && gap < 18, $"приложения сразу под хостами при ширине {size.Item1}: {gap}");
                Click(window.CollapseHostsButton);
                window.UpdateLayout();
                CheckThat(window.CaptureState.IsVisible && window.Listener.IsVisible &&
                    window.Listener.TranslatePoint(new Point(), window).Y > window.ActualHeight - 80,
                    "состояние захвата и адрес доступны внизу при свёрнутой панели");
                Click(window.ExpandHostsButton);
            }
            CheckBox Choice(string name) => window.ApplicationChoices.Children.OfType<CheckBox>()
                .Single(box => Equals(box.Tag, new JournalSource(name)));
            void Select(string name)
            {
                var box = Choice(name);
                box.IsChecked = true;
                box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            }
            Select("curl");
            CheckThat(window.Journal.Items.Cast<Exchange>().Single().ClientApplication == "curl", "фильтр приложения");
            Select(self.ProcessName);
            CheckThat(window.Journal.Items.Count == 2, "выбор нескольких приложений");
            using var har = new MemoryStream("""{"log":{"entries":[{"request":{"method":"GET","url":"https://example.test/har"},"response":{"status":200}}]}}"""u8.ToArray());
            window.ImportJournal(har);
            CheckThat(window.Journal.Items.Count == 2 && Choice("").IsChecked == false, "HAR без источника при фильтре приложений");
            var host = window.Hosts.Items.Cast<object>().Single(item => item.ToString() == "tracedesk.test");
            window.Hosts.SelectedItems.Add(host);
            window.Search.Text = "client=curl";
            await WaitUntil(() => window.Journal.Items.Count == 1);
            Click(window.ClearJournalFiltersButton);
            CheckThat(window.Search.Text.Length == 0 && window.Hosts.SelectedItems.Contains(host) &&
                Choice("curl").IsChecked == true && Choice(self.ProcessName).IsChecked == true &&
                window.Journal.Items.Count == 2 && !window.ClearJournalFiltersButton.IsEnabled,
                "очистка в панели журнала сохраняет выбор хостов и приложений");
            window.Search.Text = "empty-selection-for-reset";
            await WaitUntil(() => window.Journal.Items.Count == 0);
            Click(FindButton(window, "Сбросить фильтры"));
            CheckThat(window.Journal.Items.Count == 3 && Choice("curl").IsChecked == false, "сброс фильтра приложений");
            Console.WriteLine("PASS WPF: separate curl and .NET client processes, application selection and unknown HAR source.");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
    }

    private static async Task CheckImportedFileSources(string directory, IUserProxySettings settings)
    {
        const string fileName = "Сценарий.har";
        await using (var seed = new TraceSession(directory))
        {
            seed.Import([new(new Packet { Url = "https://import.test/from-app", ClientApplication = fileName },
                new Packet { Status = 200 }, DateTimeOffset.UtcNow, 0)]);
        }
        var window = new MainWindow(directory, settings) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            using var har = new MemoryStream("""{"log":{"entries":[{"request":{"method":"GET","url":"https://import.test/from-file"},"response":{"status":200}}]}}"""u8.ToArray());
            window.ImportJournal(har, fileName);
            await WaitUntil(() => window.Journal.Items.Count == 2);
            var file = window.ApplicationChoices.Children.OfType<CheckBox>()
                .Single(box => Equals(box.Tag, new JournalSource(fileName, IsFile: true)));
            CheckThat(file.Content is DockPanel row && row.Children[0] is IconGlyph { Kind: IconKind.File } &&
                row.Children[1] is TextBlock { Text: fileName }, "имя импорта со значком файла");
            file.IsChecked = true;
            file.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            CheckThat(window.Journal.Items.Cast<Exchange>().Single().ImportedFileName == fileName,
                "импорт фильтруется отдельно от одноимённого процесса");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
        window = new MainWindow(directory, settings) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            await WaitUntil(() => window.Journal.Items.Count == 1);
            CheckThat(window.Journal.Items.Cast<Exchange>().Single().ImportedFileName == fileName,
                "имя и выбранный фильтр файла восстанавливаются при повторном открытии");
            Console.WriteLine("PASS WPF: imported filename, file icon and persistent source filter.");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
    }
}
