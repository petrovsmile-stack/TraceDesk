using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
        var localCutoff = DateTime.Today.AddHours(12).AddMinutes(34).AddSeconds(27);
        var cutoff = new DateTimeOffset(localCutoff, TimeZoneInfo.Local.GetUtcOffset(localCutoff));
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
        var openedAt = DateTime.Now;
        options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var dialog = owner.OwnedWindows.Single(window => window.Title == "Выборочная очистка");
        if (!dialog.GetVisualDescendants().OfType<RadioButton>().Any(button =>
            Equals(button.Content, "Записи старше выделенной") && button.IsChecked == true) || journal.SelectedItem != anchor)
            throw new Exception("The split button must open a modal with the selected journal row still selected");
        CheckCompactOptions(dialog, wait);
        CheckDateTimeSelection(dialog, openedAt, localCutoff, wait);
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

    private static void CheckDateTimeSelection(Window dialog, DateTime openedAt, DateTime cutoff, Action<Func<bool>> wait)
    {
        RadioButton Choice(string caption) => dialog.GetVisualDescendants().OfType<RadioButton>()
            .Single(option => Equals(option.Content, caption));
        Choice("Записи старше даты и времени").IsChecked = true;
        var date = dialog.GetVisualDescendants().OfType<CalendarDatePicker>().Single();
        var time = dialog.GetVisualDescendants().OfType<TimePicker>().Single();
        var delete = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Удалить"));
        wait(() => date.IsEffectivelyVisible && time.IsEffectivelyVisible);
        if (date.SelectedDate is not { } day || time.SelectedTime is not { } clock ||
            day + clock < openedAt.AddSeconds(-1) || day + clock > DateTime.Now ||
            time.ClockIdentifier != "24HourClock" || !time.UseSeconds)
            throw new Exception("The date and time fields start at the current local time with second precision");
        if (!date.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_TextBox").IsReadOnly)
            throw new Exception("The date is selected through the calendar");

        var calendarButton = date.GetVisualDescendants().OfType<Button>().Single(part => part.Name == "PART_Button");
        calendarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => date.IsDropDownOpen);
        date.SelectedDate = cutoff.Date;
        date.IsDropDownOpen = false;

        var timeButton = time.GetVisualDescendants().OfType<Button>().Single(part => part.Name == "PART_FlyoutButton");
        var timePopup = time.GetVisualDescendants().OfType<Popup>().Single();
        timeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => timePopup.IsOpen);
        timePopup.IsOpen = false;
        time.SelectedTime = cutoff.TimeOfDay;

        bool Preview(int count) => delete.IsEnabled && dialog.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Text == $"Будет удалено: {count}");
        wait(() => Preview(1));
        time.SelectedTime = cutoff.AddSeconds(1).TimeOfDay;
        wait(() => Preview(2));
        Choice("Записи старше выделенной").IsChecked = true;
        wait(() => Preview(1));
        Console.WriteLine("PASS cleanup calendar and time picker, current local default and strict cutoff to the second");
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
