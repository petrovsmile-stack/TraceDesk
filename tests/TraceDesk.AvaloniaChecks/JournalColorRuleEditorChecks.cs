using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;

internal static partial class JournalColorChecks
{
    private const string StatusError = "Введите HTTP-код 100–599 или класс 1xx–5xx.";
    private const string DurationError = "Введите целое неотрицательное число миллисекунд.";

    private static void CheckInlineRuleValidation(Window editor, Action<Func<bool>> wait, string? screenshots)
    {
        var save = Find<Button>(editor, "JournalColorSaveButton");
        var name = Find<TextBox>(editor, "JournalColorRuleName");
        name.Clear();
        Check(Find<TextBlock>(editor, "JournalColorNameError") is { IsVisible: true, Text: "Введите название правила." }
            && !save.IsEnabled, "empty rule name is described beside its field");
        name.Text = "Ошибки сервера";
        var remove = editor.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) == "Удалить условие 1");
        Check(remove.Content is IconGlyph { Kind: "Clear" } && save.Content is "Сохранить",
            "conditions use the trash icon and the primary action is Save");
        Click(remove);
        Check(Find<TextBlock>(editor, "JournalColorMissingConditions") is { IsVisible: true, Text: "Добавьте хотя бы одно условие." }
            && !save.IsEnabled, "an empty condition list has its own error");
        Click(Find<Button>(editor, "JournalColorAddConditionButton"));
        var field = Find<ComboBox>(editor, "JournalColorField1");
        var comparison = Find<ComboBox>(editor, "JournalColorComparison1");
        var value = Find<TextBox>(editor, "JournalColorValue1");
        var error = Find<TextBlock>(editor, "JournalColorValueError1");
        Check(error is { IsVisible: true, Text: "Введите значение условия." } && !save.IsEnabled,
            "an empty condition value has an inline explanation");
        Check(field.Focus(NavigationMethod.Tab), "the condition selector receives keyboard focus");
        Select(field, "Статус");
        Check(ReferenceEquals(field, Find<ComboBox>(editor, "JournalColorField1")) && field.IsFocused,
            "changing a field keeps its control and focus");
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        wait(() => comparison.IsFocused);
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        wait(() => value.IsFocused);
        editor.KeyTextInput("6xx");
        wait(() => value.Text == "6xx" && error.Text == StatusError);
        value.SelectAll();
        editor.KeyTextInput("999");
        wait(() => value.Text == "999" && error.IsVisible && !save.IsEnabled);
        Check(error.Text == StatusError && AutomationProperties.GetHelpText(value) == StatusError &&
            Find<TextBlock>(RuleRows(editor)[0], "JournalColorRuleError").IsVisible,
            "an invalid HTTP status is marked next to the value and in the rule list");
        ((App)Application.Current!).ApplyTheme("Paper");
        editor.Width = editor.MinWidth;
        wait(() => editor.ClientSize.Width <= editor.MinWidth + 1);
        Capture(editor, screenshots, "manager-paper-status-error.png");
        value.SelectAll();
        editor.KeyTextInput("503");
        wait(() => value.Text == "503" && !error.IsVisible && save.IsEnabled);
        Check(!Find<TextBlock>(RuleRows(editor)[0], "JournalColorRuleError").IsVisible,
            "correcting the status to 503 enables saving and clears both marks");
    }

    private static void CheckValidationAcrossRules(Window editor, Action<Func<bool>> wait)
    {
        Click(ChooseRule(RuleRows(editor)[1]));
        var duration = Find<TextBox>(editor, "JournalColorValue2");
        var error = Find<TextBlock>(editor, "JournalColorValueError2");
        var save = Find<Button>(editor, "JournalColorSaveButton");
        foreach (var bad in new[] { "1,5", "1.5", "-1", "9223372036854775808" })
        {
            duration.Text = bad;
            Check(error is { IsVisible: true, Text: DurationError } && !save.IsEnabled,
                $"invalid millisecond value {bad} shows the duration format error");
        }
        Click(ChooseRule(RuleRows(editor)[2]));
        var erroneousRule = ChooseRule(RuleRows(editor)[1]);
        var hiddenError = ((Grid)erroneousRule.Content!).Children.OfType<TextBlock>()
            .Single(label => label.Name == "JournalColorRuleError");
        wait(() => hiddenError.IsEffectivelyVisible);
        Check(AutomationProperties.GetHelpText(erroneousRule) == DurationError && !save.IsEnabled,
            "the erroneous rule stays marked while editing another rule");
        Click(ChooseRule(RuleRows(editor)[1]));
        duration = Find<TextBox>(editor, "JournalColorValue2");
        duration.Text = "0";
        wait(() => save.IsEnabled && !Find<TextBlock>(editor, "JournalColorValueError2").IsVisible);
        duration.Text = "999";
        Click(ChooseRule(RuleRows(editor)[2]));
        Check(save.IsEnabled, "zero is a valid duration and correcting the other rule clears its error");
    }

    private static void SetRuleColor(Window editor, int paletteIndex, Action<Func<bool>> wait)
    {
        var picker = Find<Button>(editor, "JournalColorRuleSwatch");
        var flyout = (Flyout)picker.Flyout!;
        flyout.ShowAt(picker);
        wait(() => flyout.IsOpen);
        var grid = (UniformGrid)flyout.Content!;
        Click((Button)grid.Children[paletteIndex]);
        wait(() => !flyout.IsOpen);
    }

    private static void CheckColorPicker(Window editor, Action<Func<bool>> wait, string theme, string? screenshots = null)
    {
        var name = Find<TextBox>(editor, "JournalColorRuleName");
        var mode = Find<ComboBox>(editor, "JournalColorMode");
        var picker = Find<Button>(editor, "JournalColorRuleSwatch");
        Rect Location(Control control)
        {
            var field = control.FindAncestorOfType<StackPanel>()!;
            var topLeft = field.TranslatePoint(default, editor)!.Value;
            var bottomRight = field.TranslatePoint(new Point(field.Bounds.Width, field.Bounds.Height), editor)!.Value;
            return new Rect(topLeft, bottomRight);
        }
        wait(() => name.Bounds.Width > 0 && mode.Bounds.Width > 0 && picker.Bounds.Width > 0);
        var (nameRect, modeRect, colorRect) = (Location(name), Location(mode), Location(picker));
        Check(Math.Abs(nameRect.Top - modeRect.Top) <= 1 && Math.Abs(modeRect.Top - colorRect.Top) <= 1 &&
            nameRect.Right < modeRect.Left && modeRect.Right < colorRect.Left && colorRect.Right <= editor.ClientSize.Width + 1,
            $"name, highlight mode and palette share one row in {theme} at {editor.ClientSize.Width:0} DIP " +
            $"({nameRect}; {modeRect}; {colorRect})");
        if (editor.ClientSize.Width <= editor.MinWidth + 1)
        {
            var body = editor.GetVisualDescendants().OfType<LayoutTransformControl>().First();
            var original = body.LayoutTransform;
            body.LayoutTransform = new ScaleTransform(1.25, 1.25);
            wait(() => Location(mode).Top > Location(picker).Bottom);
            Check(Location(name).Right < Location(picker).Left && Location(mode).Right <= editor.ClientSize.Width + 1,
                $"highlight mode gets a full row at 125 percent scale in {theme}");
            body.LayoutTransform = original;
            wait(() => Math.Abs(Location(mode).Top - Location(name).Top) <= 1);
        }
        name.Focus(NavigationMethod.Tab);
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        wait(() => mode.IsFocused);
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        wait(() => picker.IsFocused);
        var sample = ((DockPanel)picker.Content!).Children.OfType<Border>().Single();
        var flyout = (Flyout)picker.Flyout!;
        var grid = (UniformGrid)flyout.Content!;
        var colors = grid.Children.Cast<Button>().ToArray();
        bool IsSelected(int i) => AutomationProperties.GetItemStatus(colors[i]) == "Выбран";
        bool IsPainted(string color) => sample.Background is ISolidColorBrush brush && brush.Color == Color.Parse(color);
        TopLevel OpenPalette(Key key, PhysicalKey physicalKey)
        {
            KeyRule(editor, key, physicalKey);
            wait(() => flyout.IsOpen && TopLevel.GetTopLevel(grid) != null);
            return TopLevel.GetTopLevel(grid)!;
        }
        wait(() => sample.Bounds.Width > 0);
        Check(picker.Focus(NavigationMethod.Tab) && AutomationProperties.GetName(picker) == "Цвет"
            && Equals(ToolTip.GetTip(picker), "Бирюзовый") && IsPainted(Teal)
            && !picker.GetVisualDescendants().OfType<TextBlock>().Any(),
            "the collapsed color field shows only a swatch and chevron with an accessible color");
        var host = OpenPalette(Key.Enter, PhysicalKey.Enter);
        wait(() => colors[6].IsFocused && colors[9].Bounds.Y > colors[4].Bounds.Y);
        Check(grid.Columns == 5 && colors.Length == 20 && colors[0].Bounds.Y == colors[4].Bounds.Y &&
            colors[5].Bounds.Y == colors[9].Bounds.Y && colors[19].Bounds.Y > colors[14].Bounds.Y &&
            colors[14].Bounds.Y > colors[9].Bounds.Y && colors[19].Bounds.Bottom <= grid.Bounds.Height + 1 &&
            colors[4].Bounds.X > colors[0].Bounds.X && colors[0].Bounds.X == colors[5].Bounds.X,
            $"all twenty {theme} colors are arranged in a five-by-four grid");
        Check(colors.Select(AutomationProperties.GetName).Distinct().Count() == colors.Length &&
            colors.Select(option => ((ISolidColorBrush)((Border)option.Content!).Background!).Color).Distinct().Count() == colors.Length &&
            colors.All(color => Equals(ToolTip.GetTip(color), AutomationProperties.GetName(color))) &&
            colors.Select((color, i) => ((Border)color.Content!).Child is IconGlyph { IsVisible: true, Kind: "Check" } == (i == 6)).All(mark => mark) &&
            IsSelected(6) && !grid.GetVisualDescendants().OfType<TextBlock>().Any(),
            "swatches expose named tooltips and one selected checkmark with no visible color names");
        KeyRule(host, Key.Right, PhysicalKey.ArrowRight);
        wait(() => colors[7].IsFocused);
        if (screenshots != null)
        {
            using var frame = host.CaptureRenderedFrame()!;
            frame.Save(System.IO.Path.Combine(screenshots, $"manager-{theme.ToLowerInvariant()}-palette.png"));
        }
        KeyRule(host, Key.Up, PhysicalKey.ArrowUp);
        wait(() => colors[2].IsFocused);
        KeyRule(host, Key.Escape, PhysicalKey.Escape);
        wait(() => editor.IsVisible && !flyout.IsOpen && picker.IsFocused && IsPainted(Teal));
        host = OpenPalette(Key.Space, PhysicalKey.Space);
        wait(() => colors[6].IsFocused);
        KeyRule(host, Key.Down, PhysicalKey.ArrowDown);
        wait(() => colors[11].IsFocused);
        KeyRule(host, Key.Down, PhysicalKey.ArrowDown);
        wait(() => colors[16].IsFocused);
        KeyRule(host, Key.Enter, PhysicalKey.Enter);
        wait(() => editor.IsVisible && !flyout.IsOpen && picker.IsFocused && IsSelected(16) && IsPainted("#E477AD"));
        host = OpenPalette(Key.Enter, PhysicalKey.Enter);
        wait(() => colors[16].IsFocused);
        KeyRule(host, Key.Up, PhysicalKey.ArrowUp);
        wait(() => colors[11].IsFocused);
        KeyRule(host, Key.Up, PhysicalKey.ArrowUp);
        wait(() => colors[6].IsFocused);
        KeyRule(host, Key.Space, PhysicalKey.Space);
        wait(() => editor.IsVisible && !flyout.IsOpen && picker.IsFocused && IsSelected(6) && IsPainted(Teal));
        Check(true, $"the {theme} palette supports arrows, Enter, Space, Escape and focus return");
    }

    private static void CheckCompactPayloadEditor(Window editor, Action<Func<bool>> wait, string theme)
    {
        var values = Enumerable.Range(1, 4).Select(number => Find<TextBox>(editor, $"JournalColorValue{number}")).ToArray();
        double[] wide = values.Select(value => value.Bounds.Width).ToArray();
        string?[] oldText = values.Select(value => value.Text).ToArray();
        var focused = values[3];
        Check(focused.Focus(NavigationMethod.Tab), "the response header input can receive keyboard focus");
        focused.CaretIndex = 5;
        editor.Width = editor.MinWidth;
        wait(() => editor.ClientSize.Width <= editor.MinWidth + 1 &&
            values.Zip(wide).All(pair => pair.First.Bounds.Width > pair.Second + 80));
        Check(focused.IsFocused && focused.CaretIndex == 5 && values.Select(value => value.Text).SequenceEqual(oldText),
            $"narrowing {theme} reflows all four payload values without losing content, caret or focus");
        var scroll = Find<ScrollViewer>(editor, "JournalColorConditionScroll");
        var add = Find<Button>(editor, "JournalColorAddConditionButton");
        wait(() => focused.TranslatePoint(default, scroll) is { } valueOrigin
            && valueOrigin.Y >= -1 && valueOrigin.Y + focused.Bounds.Height <= scroll.Viewport.Height + 1);
        var conditions = Find<StackPanel>(editor, "JournalColorConditions");
        Check(ReferenceEquals(add.Parent, conditions.Parent) && scroll.IsVisualAncestorOf(add) &&
            add.Bounds.Top >= conditions.Bounds.Bottom,
            "the add-condition action follows the last condition inside the scrollable editor");
        var hints = conditions.Children.Select(row => row.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Text == "Пробелы в тексте учитываются." && text.IsEffectivelyVisible));
        Check(hints.SequenceEqual([true, true, false, false]), "each body condition has its own whitespace note");
        Click(add);
        var newField = Find<ComboBox>(editor, "JournalColorField5");
        wait(() => newField.IsFocused && newField.TranslatePoint(default, scroll) is { } origin &&
            origin.Y >= -1 && origin.Y + newField.Bounds.Height <= scroll.Viewport.Height + 1);
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        wait(() => Find<ComboBox>(editor, "JournalColorComparison5").IsFocused);
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        wait(() => Find<TextBox>(editor, "JournalColorValue5").IsFocused);
        Check(true, "adding at the end brings the new field into view and preserves the condition tab order");
        Click(conditions.Children[^1].GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) == "Удалить условие 5"));
        var firstField = Find<ComboBox>(editor, "JournalColorField1");
        var firstValue = Find<TextBox>(editor, "JournalColorValue1");
        Check(firstField.Focus(NavigationMethod.Tab), "the first narrow condition is reachable");
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        wait(() => Find<ComboBox>(editor, "JournalColorComparison1").IsFocused);
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        wait(() => firstValue.IsFocused);
        Check(true, "narrow condition tab order is field, comparison, value");
    }
}
