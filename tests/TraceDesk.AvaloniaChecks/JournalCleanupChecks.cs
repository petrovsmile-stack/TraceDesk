using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using CalendarIcon = Avalonia.Controls.Shapes.Path;
using Avalonia.VisualTree;
using System.Reflection;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class JournalCleanupChecks
{
    private const string OutsideFilters = "Записи вне текущих фильтров";
    private const string WholeJournalWarning = "Ни одна запись не подходит под фильтры. Будут удалены все записи журнала на момент подсчёта.";

    internal static void Run(MainWindow owner, TraceSession session, Action<Func<bool>> wait)
    {
        CheckStorageStatus(owner, session, wait);
        var localCutoff = DateTime.Today.AddHours(12).AddMinutes(34).AddSeconds(27);
        var cutoff = new DateTimeOffset(localCutoff, TimeZoneInfo.Local.GetUtcOffset(localCutoff));
        var step = new ReproductionStep("Шаг", cutoff.AddMinutes(-2), cutoff.AddMinutes(2), null);
        JournalImport.Entry Entry(string path, DateTimeOffset started) =>
            new(new Packet { Url = "https://example.test/" + path, Method = "GET" }, new Packet { Status = 200 }, started, 0);
        session.AddReproductionStep(step);
        session.Import([Entry("keep/anchor", cutoff), Entry("keep/old", cutoff.AddSeconds(-1)), Entry("skip/old", cutoff.AddSeconds(-2))]);
        session.Annotate(session.Snapshot().Single(row => row.Path == "/keep/old"), true, "", "");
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
        CheckScopeAndThemes(dialog, wait);
        CheckDateTimeSelection(dialog, openedAt, localCutoff, wait);
        var delete = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Удалить"));
        wait(() => delete.IsEnabled);
        session.Import([Entry("keep/late", cutoff.AddSeconds(-3))]);
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => owner.OwnedWindows.All(window => window != dialog) && Rows().Length == 2);
        if (session.Snapshot().Length != 3 || session.Snapshot().Any(row => row.Path == "/keep/old") || search.Text != "/keep/")
            throw new Exception("The confirmed preview must leave filtered, new and boundary entries in place");

        CheckEmptyPreviewAndCancel(owner, session, wait);
        session.Import([Entry("skip/new", cutoff.AddSeconds(1))]);
        session.Annotate(session.Snapshot().Single(row => row.Path == "/skip/old"), true, "", "");
        options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog = owner.OwnedWindows.Single(window => window.Title == "Выборочная очистка");
        Choice(dialog, OutsideFilters).IsChecked = true;
        delete = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Удалить"));
        wait(() => delete.IsEnabled && HasText(dialog, "Будет удалено: 2") &&
            HasText(dialog, "В том числе закреплённых: 1") && HasText(dialog, "Поиск: «/keep/»"));
        if (HasText(dialog, WholeJournalWarning)) throw new Exception("A partial cleanup must not claim to remove the entire journal");
        session.Import([Entry("skip/late", cutoff.AddSeconds(-4))]);
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => !dialog.IsVisible);
        if (!session.Snapshot().Select(row => row.Path).Order().SequenceEqual(new[] { "/keep/anchor", "/keep/late", "/skip/late" }) ||
            search.Text != "/keep/" || !session.ReadReproductionSteps().SequenceEqual([step]))
            throw new Exception("Inverse cleanup must remove only previewed nonmatches regardless of their age and preserve the search and steps");

        CheckOutsideFilterAvailability(owner, search, options, step, wait);

        var clear = owner.FindControl<Button>("ClearJournalButton")!;
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => clear.IsEnabled && Rows().Length == 0);
        if (session.Snapshot().Length != 0 || !session.ReadReproductionSteps().SequenceEqual([step]) || owner.OwnedWindows.Count != 0)
            throw new Exception("The icon must immediately clear all records while retaining reproduction steps");
        Console.WriteLine("PASS Avalonia split cleanup icon and modal, filtered selection and fixed preview");
    }

    private static void CheckStorageStatus(MainWindow owner, TraceSession session, Action<Func<bool>> wait)
    {
        JournalImport.Entry Entry(string path, int bytes) =>
            new(new Packet { Url = "https://example.test/" + path, Method = "GET" },
                new Packet { Status = 200, Body = new byte[bytes] }, DateTimeOffset.UtcNow, 0);

        var limits = session.JournalLimits;
        var smallLimit = limits with { Megabytes = 1 };
        session.Import([Entry("old", 850_000)]);
        session.ConfigureJournal(smallLimit);
        session.Import([Entry("recent", 450_000)]);

        long baseBytes = new FileInfo(session.JournalPath).Length;
        long walBytes = new FileInfo(session.JournalPath + "-wal").Length;
        var storage = session.ReadJournalStorage();
        if (storage.UsedBytes > 1_000_000 || storage.DiskBytes != baseBytes + walBytes ||
            storage.DiskBytes <= 1_000_000 || session.Snapshot().Single().Path != "/recent")
            throw new Exception("The journal can stay within its cleanup quota while its database and WAL exceed it");

        var size = owner.FindControl<TextBlock>("SizeLabel")!;
        string expectedLabel = $"{JournalFormat.FormatBytes(storage.UsedBytes)} / 1 МБ";
        string expectedTip = $"На диске: {JournalFormat.FormatBytes(baseBytes + walBytes)}";
        wait(() => size.Text == expectedLabel && size.Bounds.Width > 0);
        owner.MouseMove(size.TranslatePoint(new Rect(size.Bounds.Size).Center, owner)!.Value);
        wait(() => ToolTip.GetIsOpen(size) && ToolTip.GetTip(size) is TextBlock tip && tip.Text == expectedTip);
        owner.MouseMove(default);
        wait(() => !ToolTip.GetIsOpen(size));

        session.Remove(session.Snapshot().Single().Id);
        var empty = session.ReadJournalStorage();
        if (empty.UsedBytes >= storage.UsedBytes || empty.DiskBytes < empty.UsedBytes)
            throw new Exception("Freed journal pages no longer count toward the quota");
        wait(() => size.Text == $"{JournalFormat.FormatBytes(empty.UsedBytes)} / 1 МБ");
        session.ConfigureJournal(limits);
        Console.WriteLine("PASS Avalonia journal quota, physical size on hover and refresh after removal");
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
        var dateInput = date.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_TextBox");
        if (!dateInput.IsReadOnly)
            throw new Exception("The date is selected through the calendar");
        var dateBackground = date.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Background");
        var textBackground = date.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_BorderElement");
        if (new[] { dateBackground, textBackground }.Any(border =>
                border.BorderThickness != default || border.Background is not ISolidColorBrush { Color.A: 0 }))
            throw new Exception("The date picker uses only the shared visible frame");

        var calendarButton = date.GetVisualDescendants().OfType<Button>().Single(part => part.Name == "PART_Button");
        if (AutomationProperties.GetName(calendarButton) != "Открыть календарь" ||
            !calendarButton.GetVisualDescendants().OfType<CalendarIcon>().Any(icon => icon is { Data: not null, Bounds.Width: 16, Stroke: not null }) ||
            !dateInput.Focus(NavigationMethod.Tab))
            throw new Exception("The calendar uses a recognizable named icon and a keyboard-focusable input");
        PressKey(dialog, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        wait(() => date.IsDropDownOpen);
        date.SelectedDate = cutoff.Date;
        date.IsDropDownOpen = false;

        var timeButton = time.GetVisualDescendants().OfType<Button>().Single(part => part.Name == "PART_FlyoutButton");
        var timePopup = time.GetVisualDescendants().OfType<Popup>().Single();
        if (!timeButton.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == clock.ToString(@"hh\:mm\:ss")) ||
            !timeButton.GetVisualDescendants().OfType<IconGlyph>().Any(icon => icon is { Kind: "Clock", Bounds.Width: 16 }) ||
            !timeButton.Focus(NavigationMethod.Tab))
            throw new Exception("The time field displays one hours, minutes and seconds value and takes keyboard focus");
        PressKey(dialog, Key.Space, PhysicalKey.Space);
        wait(() => timePopup.IsOpen);
        timePopup.IsOpen = false;
        time.SelectedTime = cutoff.TimeOfDay;

        bool Preview(int count) => delete.IsEnabled && dialog.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Text == $"Будет удалено: {count}");
        wait(() => Preview(1));
        time.SelectedTime = cutoff.AddSeconds(1).TimeOfDay;
        wait(() => Preview(2));
        CheckPickerLayout(dialog, date, time);
        Choice("Записи старше выделенной").IsChecked = true;
        wait(() => Preview(1));
        Console.WriteLine("PASS cleanup calendar and time picker, current local default and strict cutoff to the second");
    }

    private static void CheckPickerLayout(Window dialog, CalendarDatePicker date, TimePicker time)
    {
        var app = (App)Application.Current!;
        var layout = dialog.Content is WindowChrome chrome ? chrome.Body : (LayoutTransformControl)dialog.Content!;
        var originalTransform = layout.LayoutTransform;
        var dateFrame = date.FindAncestorOfType<Border>()!;
        var timeFrame = time.FindAncestorOfType<Border>()!;
        if (dateFrame.CornerRadius != new CornerRadius(5) || timeFrame.CornerRadius != dateFrame.CornerRadius ||
            dateFrame.Bounds.Height != 34 || timeFrame.Bounds.Height != dateFrame.Bounds.Height ||
            !Equals(dateFrame.Background, timeFrame.Background))
            throw new Exception("Visible date and time frames use the same height, rounding and fill");
        try
        {
            app.ApplyAppearance(new AppearanceSettings(FontSize: 20));
            layout.LayoutTransform = new ScaleTransform(1.5, 1.5);
            dialog.UpdateLayout();
            var belowDate = date.TranslatePoint(new Point(0, date.Bounds.Height), dialog)!.Value.Y;
            var timeStart = time.TranslatePoint(default, dialog)!.Value.Y;
            if (dateFrame.Bounds.Height != timeFrame.Bounds.Height || dateFrame.Bounds.Height <= 34 ||
                timeStart <= belowDate || new Control[] { date, time }.Any(field =>
                    field.TranslatePoint(new Point(field.Bounds.Width, 0), dialog)!.Value.X > dialog.ClientSize.Width))
                throw new Exception("The date and time fields wrap at 150% and fit the dialog at font size 20");
        }
        finally
        {
            layout.LayoutTransform = originalTransform;
            app.ApplyAppearance(new());
            dialog.UpdateLayout();
        }
    }

    private static void CheckScopeAndThemes(Window dialog, Action<Func<bool>> wait)
    {
        var choices = dialog.GetVisualDescendants().OfType<RadioButton>().ToArray();
        RadioButton Choice(string label) => choices.Single(choice => Equals(choice.Content, label));
        var filtered = Choice("По текущим фильтрам");
        var whole = Choice("Весь журнал");
        var outside = Choice(OutsideFilters);
        var delete = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Удалить"));
        var previewScope = dialog.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "CleanupPreviewScope");
        var app = (App)Application.Current!;
        string originalTheme = app.CurrentThemeKey;
        try
        {
            foreach (string theme in new[] { "Paper", "Midnight", "Harbor" })
            {
                app.ApplyTheme(theme);
                dialog.UpdateLayout();
                wait(() => delete.IsEnabled && Equals(delete.Foreground, app.Resources["Error"]));
                if (choices.Any(choice => !choice.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>()
                        .Any(indicator => indicator.Name == "OuterEllipse" && indicator.Bounds.Width > 0)))
                    throw new Exception($"Cleanup choices must use round radio indicators in {theme}");
            }

            void ChooseWithKeyboard(RadioButton option)
            {
                if (!option.Focus(NavigationMethod.Tab)) throw new Exception("Cleanup option could not receive focus");
                PressKey(dialog, Key.Space, PhysicalKey.Space);
            }

            ChooseWithKeyboard(whole);
            if (whole.IsChecked != true || filtered.IsChecked == true)
                throw new Exception("Only one cleanup scope can be selected");
            wait(() => HasText(dialog, "Будет удалено: 2") && previewScope.Text == "Весь журнал");
            ChooseWithKeyboard(filtered);
            wait(() => HasText(dialog, "Будет удалено: 1") && HasText(dialog, "В том числе закреплённых: 1") &&
                previewScope.Text == "По текущим фильтрам");
            ChooseWithKeyboard(outside);
            wait(() => HasText(dialog, "Будет удалено: 1") && HasText(dialog, "Поиск: «/keep/»") &&
                previewScope.Text == OutsideFilters && !whole.IsEffectivelyVisible && !filtered.IsEffectivelyVisible);
            ChooseWithKeyboard(Choice("Все записи"));
            wait(() => HasText(dialog, "Будет удалено: 2") && whole.IsEffectivelyVisible &&
                filtered.IsEffectivelyVisible && filtered.IsChecked == true);
            ChooseWithKeyboard(Choice("Записи старше выделенной"));
            wait(() => HasText(dialog, "Будет удалено: 1"));
        }
        finally { app.ApplyTheme(originalTheme); }
        Console.WriteLine("PASS cleanup radio indicators and delete accent in Paper, Midnight and Harbor, keyboard scope and pinned preview");
    }

    private static void CheckEmptyPreviewAndCancel(MainWindow owner, TraceSession session, Action<Func<bool>> wait)
    {
        var restriction = "Хост: " + new string('л', 280);
        var dialog = new JournalCleanupWindow(session, null, _ => false, "Записи текущего шага", restriction, allowOutsideFilter: false);
        _ = WindowChrome.ShowDialog<int?>(dialog, owner, "Clear");
        var cancel = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Отмена"));
        var delete = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Удалить"));
        wait(() => cancel.IsFocused && HasText(dialog, "Нет записей для удаления"));
        var scope = dialog.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == restriction && text.IsEffectivelyVisible);
        if (delete.IsEnabled || delete.IsDefault || scope.MaxLines > 3 || !Equals(ToolTip.GetTip(scope), restriction))
            throw new Exception("An empty preview disables deletion and a long scope remains readable in its tooltip");
        PressKey(dialog, Key.Escape, PhysicalKey.Escape);
        wait(() => !dialog.IsVisible);
        if (session.Snapshot().Length != 3) throw new Exception("Escape must not delete any journal records");

        const string failure = "Проверка ошибки предпросмотра.";
        var failingDialog = new JournalCleanupWindow(session, null, _ => throw new InvalidOperationException(failure),
            "По текущим фильтрам", "Проверочный фильтр", allowOutsideFilter: true);
        _ = WindowChrome.ShowDialog<int?>(failingDialog, owner, "Clear");
        failingDialog.GetVisualDescendants().OfType<RadioButton>().Single(b => Equals(b.Content, "Все записи")).IsChecked = true;
        wait(() => HasText(failingDialog, "Не удалось подсчитать записи.") && HasText(failingDialog, failure));
        if (failingDialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Удалить")).IsEnabled)
            throw new Exception("A failed cleanup preview must leave deletion disabled");
        PressKey(failingDialog, Key.Escape, PhysicalKey.Escape);
        wait(() => !failingDialog.IsVisible);
        Console.WriteLine("PASS empty preview, long scope tooltip, safe initial focus and Escape");
    }

    private static void CheckOutsideFilterAvailability(MainWindow owner, TextBox search, Button options,
        ReproductionStep step, Action<Func<bool>> wait)
    {
        Window Open()
        {
            options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return owner.OwnedWindows.Single(window => window.Title == "Выборочная очистка");
        }
        void Cancel(Window dialog)
        {
            PressKey(dialog, Key.Escape, PhysicalKey.Escape);
            wait(() => !dialog.IsVisible);
        }

        search.Text = "example.test";
        var dialog = Open();
        Choice(dialog, OutsideFilters).IsChecked = true;
        wait(() => HasText(dialog, "Нет записей для удаления"));
        if (dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Удалить")).IsEnabled ||
            HasText(dialog, WholeJournalWarning))
            throw new Exception("Matching every row leaves nothing to delete outside the filter");
        Cancel(dialog);

        search.Text = "/missing/";
        dialog = Open();
        Choice(dialog, OutsideFilters).IsChecked = true;
        wait(() => HasText(dialog, "Будет удалено: 3") && HasText(dialog, WholeJournalWarning));
        Choice(dialog, "Все записи").IsChecked = true;
        Choice(dialog, "Весь журнал").IsChecked = true;
        wait(() => HasText(dialog, "Будет удалено: 3") && !HasText(dialog, WholeJournalWarning));
        Cancel(dialog);

        var showStep = typeof(MainWindow).GetMethod("ShowReproductionStep", BindingFlags.Instance | BindingFlags.NonPublic)!;
        showStep.Invoke(owner, [step]);
        dialog = Open();
        if (Choice(dialog, OutsideFilters).IsEffectivelyVisible || !Choice(dialog, "Записи текущего шага").IsEffectivelyVisible)
            throw new Exception("The current step must offer its own scope with no inverse-filter mode");
        Cancel(dialog);
        showStep.Invoke(owner, [null]);

        search.Clear();
        dialog = Open();
        if (Choice(dialog, OutsideFilters).IsEffectivelyVisible)
            throw new Exception("Without an active filter there is no inverse-filter mode");
        Cancel(dialog);
        Console.WriteLine("PASS inverse cleanup availability, full-removal warning and empty preview");
    }

    private static RadioButton Choice(Window dialog, string label) => dialog.GetVisualDescendants().OfType<RadioButton>()
        .Single(choice => Equals(choice.Content, label));

    private static bool HasText(Window dialog, string text) => dialog.GetVisualDescendants().OfType<TextBlock>()
        .Any(block => block.Text == text && block.IsEffectivelyVisible);

    private static void PressKey(Window dialog, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        dialog.KeyPress(key, modifiers, physicalKey, key == Key.Space ? " " : null);
        if (dialog.IsVisible) dialog.KeyRelease(key, modifiers, physicalKey, key == Key.Space ? " " : null);
    }
}
