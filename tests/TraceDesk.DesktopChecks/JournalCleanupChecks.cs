using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using TraceDesk.Core;
using TraceDesk.Desktop;

internal static partial class Program
{
    private static async Task CheckJournalCleanup()
    {
        var profile = Directory.CreateTempSubdirectory("tracedesk-wpf-cleanup-");
        var window = new MainWindow(profile.FullName, new TestProxySettings())
            { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            var session = (TraceSession)typeof(MainWindow).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var journal = (DataGrid)window.FindName("Journal");
            var search = (TextBox)window.FindName("Search");
            var options = (Button)window.FindName("JournalCleanupOptionsButton");
            var clear = (Button)window.FindName("ClearJournalButton");
            var cutoff = DateTimeOffset.Now.AddMinutes(-1);
            JournalImport.Entry Entry(string path, DateTimeOffset started) =>
                new(new Packet { Url = "https://example.test/" + path, Method = "GET" }, new Packet { Status = 200 }, started, 0);
            session.Import([Entry("keep/anchor", cutoff), Entry("keep/old", cutoff.AddSeconds(-1)), Entry("skip/old", cutoff.AddSeconds(-2))]);
            search.Text = "/keep/";
            await WaitUntil(() => journal.Items.Count == 2);
            var anchor = journal.Items.OfType<Exchange>().Single(row => row.Path == "/keep/anchor");
            journal.SelectedItem = anchor;
            var open = window.Dispatcher.InvokeAsync(() => options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            Window? dialog = null;
            try
            {
                await WaitUntil(() => (dialog = window.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.Title == "Выборочная очистка")) != null);
                dialog!.Opacity = 0;
                var delete = Children<Button>(dialog).Single(button => Equals(button.Content, "Удалить"));
                await WaitUntil(() => delete.IsEnabled);
                if (!Children<RadioButton>(dialog).Any(button =>
                    Equals(button.Content, "Записи старше выделенной") && button.IsChecked == true) || journal.SelectedItem != anchor)
                    throw new Exception("WPF cleanup modal must retain the selected row and choose its start as the cutoff");
                session.Import([Entry("keep/late", cutoff.AddSeconds(-3))]);
                delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await open.Task;
                if (session.Snapshot().Length != 3 || session.Snapshot().Any(row => row.Path == "/keep/old") || search.Text != "/keep/")
                    throw new Exception("WPF cleanup must remove only the confirmed preview without resetting its filter");
            }
            finally { if (dialog?.IsLoaded == true) dialog.Close(); }

            session.Import([Entry("skip/new", cutoff.AddSeconds(1))]);
            session.Annotate(session.Snapshot().Single(row => row.Path == "/skip/old"), true, "", "");
            open = window.Dispatcher.InvokeAsync(() => options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            try
            {
                await WaitUntil(() => (dialog = window.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.Title == "Выборочная очистка")) != null);
                dialog!.Opacity = 0;
                var outside = Children<RadioButton>(dialog).Single(button => Equals(button.Content, "Записи вне текущих фильтров"));
                var whole = Children<RadioButton>(dialog).Single(button => Equals(button.Content, "Весь журнал"));
                var delete = FindButton(dialog, "Удалить");
                bool Shows(string text) => Children<TextBlock>(dialog).Any(block => block.IsVisible && block.Text == text);
                outside.IsChecked = true;
                await WaitUntil(() => delete.IsEnabled && Shows("Будет удалено: 2") &&
                    Shows("В том числе закреплённых: 1") && Shows("Поиск: «/keep/»") && !whole.IsVisible);

                session.Import([Entry("skip/late", cutoff.AddSeconds(-4))]);
                delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await open.Task;
                if (!session.Snapshot().Select(row => row.Path).Order().SequenceEqual(new[] { "/keep/anchor", "/keep/late", "/skip/late" }) ||
                    search.Text != "/keep/")
                    throw new Exception("WPF inverse cleanup must preserve matching rows, rows added after preview and the active search");
            }
            finally { if (dialog?.IsLoaded == true) dialog.Close(); }

            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntil(() => clear.IsEnabled && journal.Items.Count == 0);
            if (session.Snapshot().Length != 0 || window.OwnedWindows.Count != 0)
                throw new Exception("WPF clear icon must immediately remove every entry");
            Console.WriteLine("PASS WPF split cleanup icon and modal, filtered and inverse selection, fixed preview");
        }
        finally
        {
            if (window.IsLoaded) window.Close();
            await WaitUntil(() => !window.IsLoaded);
            profile.Delete(true);
        }
    }
}
