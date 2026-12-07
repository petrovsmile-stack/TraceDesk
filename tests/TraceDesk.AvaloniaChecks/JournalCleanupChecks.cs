using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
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
        CheckCompactOptions(dialog, wait);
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

    private static void CheckCompactOptions(Window dialog, Action<Func<bool>> wait)
    {
        var choices = dialog.GetVisualDescendants().OfType<RadioButton>().ToArray();
        RadioButton Choice(string label) => choices.Single(choice => Equals(choice.Content, label));
        Border Box(RadioButton choice) => choice.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Box");
        bool Tick(RadioButton choice) => choice.GetVisualDescendants().OfType<IconGlyph>().Single(part => part.Name == "Tick").IsVisible;

        var filtered = Choice("По текущим фильтрам");
        var whole = Choice("Весь журнал");
        var app = (App)Application.Current!;
        string originalTheme = app.CurrentThemeKey;
        try
        {
            foreach (string theme in new[] { "Paper", "Midnight", "Harbor" })
            {
                app.ApplyTheme(theme);
                dialog.UpdateLayout();
                wait(() => Equals(Box(filtered).Background, app.Resources["Accent"]));
                if (choices.Any(choice => Box(choice).Bounds.Size != new Size(15, 15) ||
                    Box(choice).CornerRadius != new CornerRadius(3) || Tick(choice) != (choice.IsChecked == true)))
                    throw new Exception($"Cleanup choices must use compact square indicators and visible ticks in {theme}");
            }

            void ChooseWithKeyboard(RadioButton option)
            {
                if (!option.Focus(NavigationMethod.Tab)) throw new Exception("Cleanup option could not receive focus");
                dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            }

            ChooseWithKeyboard(whole);
            if (whole.IsChecked != true || filtered.IsChecked == true)
                throw new Exception("Only one cleanup scope can be selected");
            ChooseWithKeyboard(filtered);
        }
        finally { app.ApplyTheme(originalTheme); }
        Console.WriteLine("PASS compact cleanup indicators in Paper, Midnight and Harbor, keyboard selection and exclusivity");
    }
}
