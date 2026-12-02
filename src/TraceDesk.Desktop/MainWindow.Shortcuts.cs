using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private bool wrapLines;
    private string wrapShortcut = "Alt+Z", filtersShortcut = "Ctrl+Shift+F";
    private string compareShortcut = "D", deleteShortcut = "Del", commentShortcut = "C";
    private string editReplayShortcut = "R", editAliasShortcut = "F2";
    private string previousDifferenceShortcut = "S", nextDifferenceShortcut = "J";
    private (Key Key, ModifierKeys Modifiers) compareGesture, deleteGesture;
    private (Key Key, ModifierKeys Modifiers) previousDifferenceGesture, nextDifferenceGesture;
    private (Key Key, ModifierKeys Modifiers)? commentGesture, editReplayGesture, editAliasGesture;
    private readonly KeyBinding wrapBinding = new(), filtersBinding = new();

    private static KeyGesture? ReadShortcut(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            var gesture = new KeyGestureConverter().ConvertFromInvariantString(text.Trim()) as KeyGesture;
            if (gesture == null || (gesture.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 ||
                gesture.Modifiers.HasFlag(ModifierKeys.Windows)) return null;
            if (gesture.Modifiers == ModifierKeys.Control && gesture.Key is Key.C or Key.X or Key.V or Key.A or Key.F or Key.Z or Key.Y or Key.S) return null;
            if (gesture.Modifiers == ModifierKeys.Alt && gesture.Key == Key.F4) return null;
            return gesture;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException) { return null; }
    }

    private static (Key Key, ModifierKeys Modifiers)? ReadJournalShortcut(string? text)
    {
        if (ReadShortcut(text) is { } gesture) return (gesture.Key, gesture.Modifiers);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            text = text.Trim();
            var modifiers = ModifierKeys.None;
            if (text.StartsWith("Shift+", StringComparison.OrdinalIgnoreCase))
            {
                modifiers = ModifierKeys.Shift;
                text = text[6..].Trim();
            }
            var key = text.Equals("Del", StringComparison.OrdinalIgnoreCase) ? Key.Delete
                : new KeyConverter().ConvertFromInvariantString(text) as Key?;
            if (key is Key.Delete or (>= Key.A and <= Key.Z) or (>= Key.D0 and <= Key.D9) or (>= Key.F2 and <= Key.F12))
                return (key.Value, modifiers);
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException) { }
        return null;
    }

    private static bool DistinctShortcuts(KeyGesture wrap, KeyGesture filters,
        (Key Key, ModifierKeys Modifiers) compare, (Key Key, ModifierKeys Modifiers) delete,
        params (Key Key, ModifierKeys Modifiers)?[] optional)
    {
        var gestures = new HashSet<(Key, ModifierKeys)> { (wrap.Key, wrap.Modifiers), (filters.Key, filters.Modifiers), compare, delete };
        return gestures.Count == 4 && optional.All(gesture => gesture == null || gestures.Add(gesture.Value));
    }

    private static bool DistinctDifferenceShortcuts(KeyGesture wrap, KeyGesture filters,
        (Key Key, ModifierKeys Modifiers) previous, (Key Key, ModifierKeys Modifiers) next)
    {
        var gestures = new HashSet<(Key, ModifierKeys)>
        {
            (wrap.Key, wrap.Modifiers), (filters.Key, filters.Modifiers), (Key.F3, ModifierKeys.None),
            (Key.F3, ModifierKeys.Shift), previous, next
        };
        return gestures.Count == 6;
    }

    private void DifferenceShortcutPressed(object sender, KeyEventArgs e)
    {
        if (ToolWorkspace.Content is not ExchangeComparison comparison) return;
        var gesture = (e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        int direction = gesture == previousDifferenceGesture ? -1 : gesture == nextDifferenceGesture ? 1 : 0;
        if (direction == 0) return;
        var source = e.OriginalSource as DependencyObject;
        if (Ancestor<TextBoxBase>(source) == null && Ancestor<MenuItem>(source) == null &&
            comparison.NavigateDifference(direction)) e.Handled = true;
    }

    private void SetupShortcuts()
    {
        void Bind(KeyBinding binding, string name, string gesture, Action action)
        {
            var command = new RoutedCommand(name, typeof(MainWindow));
            CommandBindings.Add(new CommandBinding(command, (_, e) => { action(); e.Handled = true; }));
            binding.Command = command;
            binding.Gesture = ReadShortcut(gesture)!;
            InputBindings.Add(binding);
        }
        Bind(wrapBinding, "ToggleWrap", wrapShortcut, ToggleWrap);
        Bind(filtersBinding, "JournalFilters", filtersShortcut, () => EditJournalFilters(this, new RoutedEventArgs()));
        Journal.PreviewKeyDown += JournalShortcutPressed;
        PreviewKeyDown += DifferenceShortcutPressed;
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Save,
            (_, e) =>
            {
                switch (ToolWorkspace.Content)
                {
                    case ScriptRuleEditor editor: editor.Save(); break;
                    case RuleDialog.MapEditorPanel editor: editor.Save(); break;
                    default: return;
                }
                e.Handled = true;
            },
            (_, e) =>
            {
                if (ToolWorkspace.Content is not (ScriptRuleEditor or RuleDialog.MapEditorPanel)) return;
                e.CanExecute = true;
                e.Handled = true;
            }));
        WrapMenu.IsChecked = wrapLines;
        UpdateShortcutLabels();
    }

    private void UpdateShortcutLabels()
    {
        WrapMenu.InputGestureText = wrapShortcut;
        FiltersMenu.InputGestureText = filtersShortcut;
        compareGesture = ReadJournalShortcut(compareShortcut)!.Value;
        deleteGesture = ReadJournalShortcut(deleteShortcut)!.Value;
        commentGesture = ReadJournalShortcut(commentShortcut);
        editReplayGesture = ReadJournalShortcut(editReplayShortcut);
        editAliasGesture = ReadJournalShortcut(editAliasShortcut);
        previousDifferenceGesture = ReadJournalShortcut(previousDifferenceShortcut)!.Value;
        nextDifferenceGesture = ReadJournalShortcut(nextDifferenceShortcut)!.Value;
        Resources["PreviousDifferenceHint"] = $"Предыдущая группа изменений ({previousDifferenceShortcut})";
        Resources["NextDifferenceHint"] = $"Следующая группа изменений ({nextDifferenceShortcut})";
        ApplyWrapResources(this);
    }

    private void JournalShortcutPressed(object sender, KeyEventArgs e)
    {
        if (Journal.SelectedItems.Count == 0 || Ancestor<TextBoxBase>(e.OriginalSource as DependencyObject) != null) return;
        var gesture = (e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        if (Journal.SelectedItems.Count == 1 && Selected is { } entry)
        {
            Action? action = gesture == commentGesture ? () => EditJournalComment(entry) :
                gesture == editAliasGesture ? () => OpenJournalAlias(entry) :
                gesture == editReplayGesture && CanEditAndReplay(entry) ? () => EditAndReplay(entry) : null;
            if (action != null)
            {
                e.Handled = true;
                if (!e.IsRepeat) action();
                return;
            }
        }
        if (gesture != compareGesture && gesture != deleteGesture) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (gesture == compareGesture) CompareJournalSelection();
        else RemoveJournalRows(Journal.SelectedItems.OfType<Exchange>().ToArray());
    }
    private void WrapMenuClicked(object sender, RoutedEventArgs e) => ToggleWrap();
    private void ToggleWrap()
    {
        wrapLines = !wrapLines;
        ApplyWrap();
        SavePreferences();
    }
    private void ApplyWrap()
    {
        WrapMenu.IsChecked = wrapLines;
        ApplyWrapResources(this);
    }

    private void ApplyWrapResources(Window window)
    {
        window.Resources["DataWrapEnabled"] = wrapLines;
        window.Resources["DataTextWrapping"] = wrapLines ? TextWrapping.Wrap : TextWrapping.NoWrap;
        window.Resources["DataHorizontalScroll"] = wrapLines ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        window.Resources["DataWrapHint"] = $"Перенос строк ({wrapShortcut})";
        foreach (Window child in window.OwnedWindows) ApplyWrapResources(child);
    }

    internal static void SetUpEditorWindow(Window window, CheckBox? toggle = null)
    {
        Window? owner = window.Owner;
        while (owner != null && owner is not MainWindow) owner=owner.Owner;
        if (owner is not MainWindow main) return;
        main.ApplyWrapResources(window);
        window.PreviewKeyDown += (_, e) =>
        {
            if (main.wrapBinding.Gesture?.Matches(window,e) != true) return;
            e.Handled = true;
            if (!e.IsRepeat) main.ToggleWrap();
        };
        if (toggle != null)
        {
            toggle.SetResourceReference(CheckBox.IsCheckedProperty,"DataWrapEnabled");
            toggle.SetResourceReference(FrameworkElement.ToolTipProperty,"DataWrapHint");
            toggle.Click += (_,_) => main.ToggleWrap();
        }
    }

    private UIElement ShortcutSettings()
    {
        var panel = new StackPanel { Margin = new Thickness(10) };
        var wrapKey = Ui.Text(wrapShortcut);
        var filterKey = Ui.Text(filtersShortcut);
        var compareKey = Ui.Text(compareShortcut);
        var deleteKey = Ui.Text(deleteShortcut);
        var commentKey = Ui.Text(commentShortcut);
        var previousDifferenceKey = Ui.Text(previousDifferenceShortcut);
        var nextDifferenceKey = Ui.Text(nextDifferenceShortcut);
        var editReplayKey = Ui.Text(editReplayShortcut);
        var editAliasKey = Ui.Text(editAliasShortcut);
        Ui.Field(panel, "Переключить перенос строк", wrapKey);
        Ui.Field(panel, "Открыть фильтры журнала", filterKey);
        Ui.Field(panel, "Добавить в сравнение", compareKey);
        Ui.Field(panel, "Удалить выделенные записи", deleteKey);
        Ui.Field(panel, "Добавить комментарий", commentKey);
        Ui.Field(panel, "Предыдущая группа изменений в сравнении", previousDifferenceKey);
        Ui.Field(panel, "Следующая группа изменений в сравнении", nextDifferenceKey);
        Ui.Field(panel, "Изменить и повторить запрос", editReplayKey);
        Ui.Field(panel, "Задать или переименовать алиас", editAliasKey);
        const string guidance = "Перенос и фильтры используют Ctrl или Alt. Для команд журнала и сравнения подойдут и одиночные клавиши.";
        var hint = new TextBlock { Text = guidance, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 5, 3, 8) };
        panel.Children.Add(hint);
        var buttons = new WrapPanel();
        buttons.Children.Add(Ui.Primary(Ui.Button("Сохранить сочетания", () =>
        {
            var a = ReadShortcut(wrapKey.Text);
            var b = ReadShortcut(filterKey.Text);
            var c = ReadJournalShortcut(compareKey.Text);
            var d = ReadJournalShortcut(deleteKey.Text);
            var comment = ReadJournalShortcut(commentKey.Text);
            var previousDifference = ReadJournalShortcut(previousDifferenceKey.Text);
            var nextDifference = ReadJournalShortcut(nextDifferenceKey.Text);
            var replay = ReadJournalShortcut(editReplayKey.Text);
            var alias = ReadJournalShortcut(editAliasKey.Text);
            if (a == null || b == null || c == null || d == null ||
                (comment == null && !string.IsNullOrWhiteSpace(commentKey.Text)) ||
                (replay == null && !string.IsNullOrWhiteSpace(editReplayKey.Text)) ||
                (alias == null && !string.IsNullOrWhiteSpace(editAliasKey.Text)) ||
                !DistinctShortcuts(a, b, c.Value, d.Value, comment, replay, alias))
            {
                hint.Text = "Укажите разные допустимые сочетания. " + guidance;
                (a == null ? wrapKey : b == null ? filterKey : c == null ? compareKey : d == null ? deleteKey :
                    comment == null && !string.IsNullOrWhiteSpace(commentKey.Text) ? commentKey :
                    alias == null && !string.IsNullOrWhiteSpace(editAliasKey.Text) ? editAliasKey : editReplayKey).Focus();
                return;
            }
            if (previousDifference == null || nextDifference == null ||
                !DistinctDifferenceShortcuts(a, b, previousDifference.Value, nextDifference.Value))
            {
                hint.Text = "Укажите разные сочетания для перехода между отличиями. F3 используется для поиска.";
                (nextDifference == null ? nextDifferenceKey : previousDifferenceKey).Focus();
                return;
            }
            var converter = new KeyGestureConverter();
            var previous = (wrapShortcut, filtersShortcut, compareShortcut, deleteShortcut, commentShortcut);
            var previousNavigation = (previousDifferenceShortcut, nextDifferenceShortcut);
            var previousActions = (editReplayShortcut, editAliasShortcut);
            (wrapShortcut, filtersShortcut) = (converter.ConvertToInvariantString(a)!, converter.ConvertToInvariantString(b)!);
            (compareShortcut, deleteShortcut, commentShortcut) = (compareKey.Text.Trim(), deleteKey.Text.Trim(), commentKey.Text.Trim());
            (previousDifferenceShortcut, nextDifferenceShortcut) = (previousDifferenceKey.Text.Trim(), nextDifferenceKey.Text.Trim());
            (editReplayShortcut, editAliasShortcut) = (editReplayKey.Text.Trim(), editAliasKey.Text.Trim());
            if (!SavePreferences())
            {
                (wrapShortcut, filtersShortcut, compareShortcut, deleteShortcut, commentShortcut) = previous;
                (previousDifferenceShortcut, nextDifferenceShortcut) = previousNavigation;
                (editReplayShortcut, editAliasShortcut) = previousActions;
                hint.Text = Feedback.Text;
                return;
            }
            wrapBinding.Gesture = a;
            filtersBinding.Gesture = b;
            UpdateShortcutLabels();
            hint.Text = "Настройки сохранены.";
        })));
        buttons.Children.Add(Ui.Button("По умолчанию", () =>
        {
            wrapKey.Text = "Alt+Z";
            filterKey.Text = "Ctrl+Shift+F";
            compareKey.Text = "D";
            deleteKey.Text = "Del";
            commentKey.Text = "C";
            previousDifferenceKey.Text = "S";
            nextDifferenceKey.Text = "J";
            editReplayKey.Text = "R";
            editAliasKey.Text = "F2";
        }));
        panel.Children.Add(buttons);
        Ui.Field(panel, "Команды редакторов", new TextBlock { Text = "Ctrl+F   Поиск\nEsc   Закрыть поиск\nCtrl+S   Сохранить скрипт\nCtrl+Enter   Выполнить преобразование JSON", LineHeight = 22 });
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
