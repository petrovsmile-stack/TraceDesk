using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class JournalCleanupChecks
{
    internal static void Run(MainWindow owner, TraceSession session, Action<Func<bool>> wait)
    {
        var cutoff = DateTimeOffset.Now.AddMinutes(-1);
        var step = new ReproductionStep("Шаг", cutoff.AddMinutes(-2), cutoff.AddMinutes(2), null);
        JournalImport.Entry Entry(string path, DateTimeOffset started) =>
            new(new Packet { Url = "https://example.test/" + path, Method = "GET" }, new Packet { Status = 200 }, started, 0);
        session.AddReproductionStep(step);
        session.Import([Entry("keep/anchor", cutoff), Entry("keep/old", cutoff.AddSeconds(-1)), Entry("skip/old", cutoff.AddSeconds(-2))]);
        var journal = owner.FindControl<DataGrid>("Journal")!;
        var search = owner.FindControl<TextBox>("UrlSearch")!;
        search.Text = "/keep/";
        Exchange[] Rows() => (journal.ItemsSource as IEnumerable<Exchange>)?.ToArray() ?? [];
        wait(() => Rows().Length == 2);
        var anchor = Rows().Single(row => row.Path == "/keep/anchor");
        journal.SelectedItem = anchor;
        var options = owner.FindControl<Button>("JournalCleanupOptionsButton")!;
        options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var dialog = owner.OwnedWindows.Single(window => window.Title == "Выборочная очистка");
        if (!dialog.GetVisualDescendants().OfType<RadioButton>().Any(button =>
            Equals(button.Content, "Записи старше выделенной") && button.IsChecked == true) || journal.SelectedItem != anchor)
            throw new Exception("The split button must open a modal with the selected journal row still selected");
        var delete = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Удалить"));
        wait(() => delete.IsEnabled);
        session.Import([Entry("keep/late", cutoff.AddSeconds(-3))]);
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => owner.OwnedWindows.All(window => window != dialog) && Rows().Length == 2);
        if (session.Snapshot().Length != 3 || session.Snapshot().Any(row => row.Path == "/keep/old") || search.Text != "/keep/")
            throw new Exception("The confirmed preview must leave filtered, new and boundary entries in place");

        var clear = owner.FindControl<Button>("ClearJournalButton")!;
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => clear.IsEnabled && Rows().Length == 0);
        if (session.Snapshot().Length != 0 || !session.ReadReproductionSteps().SequenceEqual([step]) || owner.OwnedWindows.Count != 0)
            throw new Exception("The icon must immediately clear all records while retaining reproduction steps");
        Console.WriteLine("PASS Avalonia split cleanup icon and modal, filtered selection and fixed preview");
    }
}
