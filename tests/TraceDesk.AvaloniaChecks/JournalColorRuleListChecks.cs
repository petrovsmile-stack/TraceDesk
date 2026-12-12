using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;

internal static partial class JournalColorChecks
{
    private static Grid[] RuleRows(Window editor) => Find<StackPanel>(editor, "JournalColorRulesList").Children.Cast<Grid>().ToArray();
    private static Button ChooseRule(Grid row) => Find<Button>(row, "JournalColorChooseRule");
    private static Border RuleHandle(Grid row) => Find<Border>(row, "JournalColorRuleDragHandle");
    private static Button RemoveRuleButton(Grid row) => Find<Button>(row, "JournalColorRemoveRule");
    private static string[] RuleOrder(Window editor) => RuleRows(editor).Select(row => AutomationProperties.GetName(ChooseRule(row))!).ToArray();

    private static void CheckRuleListDeletion(Window editor, Action<Func<bool>> wait, string? screenshots)
    {
        var rows = RuleRows(editor);
        wait(() => rows.Length == 3 && rows.All(row => row.Bounds.Width > 0));
        Check(!editor.GetVisualDescendants().OfType<Button>().Any(button =>
            button.Content is "Выше" or "Ниже" or "Удалить"), "rule rows replace the three old bottom actions");
        Click(ChooseRule(rows[2]));
        rows = RuleRows(editor);
        var first = rows[0];
        var choose = ChooseRule(first);
        var remove = RemoveRuleButton(first);
        var box = Find<TextBox>(editor, "JournalColorRuleName");
        Check(box.Text == "Самовывоз", "the third rule is being edited");
        editor.MouseMove(new Point(editor.ClientSize.Width - 8, 58));
        wait(() => remove.Opacity == 0 && !remove.IsHitTestVisible);
        var originalNameBounds = choose.Bounds;
        editor.MouseMove(OwnerPoint(editor, first));
        wait(() => remove.Opacity == 1 && remove.IsHitTestVisible);
        Check(choose.Bounds == originalNameBounds, "revealing the cross keeps the name in place");
        Check(RemoveRuleButton(rows[2]) is { Opacity: 1, IsHitTestVisible: true },
            "the selected rule keeps its delete button while another row is hovered");
        foreach (var row in rows)
        {
            var selection = ChooseRule(row);
            var presenter = selection.GetVisualDescendants().OfType<ContentPresenter>()
                .First(p => p.Name == "PART_ContentPresenter");
            Check(presenter.BorderThickness == new Thickness(0), "the rule button has no idle or selected outline");
        }
        Check(rows[2].Background is ISolidColorBrush brush && brush.Color != Colors.Transparent,
            "the selected rule keeps a filled row background");
        var check = rows[2].Children.OfType<CheckBox>().Single();
        var label = ChooseRule(rows[2]).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Самовывоз");
        check.IsChecked = false;
        Check(label.Classes.Contains("muted") && ChooseRule(rows[2]).IsEffectivelyEnabled,
            "a disabled rule stays editable and its name is muted even when selected");
        Capture(editor, screenshots, "manager-disabled-rule.png");
        check.IsChecked = true;
        Check(!label.Classes.Contains("muted"), "re-enabling the rule restores the normal label");
        Capture(editor, screenshots, "manager-row-hover.png");
        MouseRulePress(editor, OwnerPoint(editor, remove));
        MouseRuleRelease(editor, OwnerPoint(editor, remove));
        wait(() => RuleRows(editor).Length == 2);
        Check(box.Text == "Самовывоз" && Find<TextBox>(editor, "JournalColorRuleName").Text == "Самовывоз"
            && RuleOrder(editor).SequenceEqual(["Медленные ответы", "Самовывоз"]),
            "deleting a different row keeps the edited rule selected");
        rows = RuleRows(editor);
        var handle = RuleHandle(rows[1]);
        Check(handle.Focus(NavigationMethod.Tab), "the selected rule drag handle can receive keyboard focus");
        var enabled = rows[1].Children.OfType<CheckBox>().Single();
        var name = ChooseRule(rows[1]);
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        wait(() => enabled.IsFocused);
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        wait(() => name.IsFocused);
        KeyRule(editor, Key.Tab, PhysicalKey.Tab);
        var selectedRemove = RemoveRuleButton(rows[1]);
        wait(() => selectedRemove.IsFocused && selectedRemove.Opacity == 1);
        Check(handle.Bounds.Right <= enabled.Bounds.Left && enabled.Bounds.Right <= name.Bounds.Left &&
            name.Bounds.Right <= selectedRemove.Bounds.Left, "row visual and tab order starts at the handle and ends at remove");
        KeyRule(editor, Key.Space, PhysicalKey.Space);
        wait(() => RuleRows(editor).Length == 1 && ChooseRule(RuleRows(editor)[0]).IsFocused);
        Check(Find<TextBox>(editor, "JournalColorRuleName").Text == "Медленные ответы",
            "keyboard deletion selects and focuses the adjacent remaining rule");
    }

    private static void CheckRuleListReordering(Window editor, Action<Func<bool>> wait, string? screenshots)
    {
        var rows = RuleRows(editor);
        var nameBox = Find<TextBox>(editor, "JournalColorRuleName");
        Check(nameBox.Text == "Самовывоз", "the edited rule starts after both higher-priority rules");
        var indicator = Find<Border>(editor, "JournalColorDropIndicator");
        var handle = RuleHandle(rows[2]);
        var destination = OwnerPoint(editor, rows[0], new Point(20, 2));
        var outside = new Point(editor.ClientSize.Width - 45, destination.Y);
        BeginRuleDrag(editor, handle, destination);
        wait(() => indicator.IsVisible);
        Capture(editor, screenshots, "manager-rule-insertion.png");
        editor.MouseMove(outside, RawInputModifiers.LeftMouseButton);
        wait(() => !indicator.IsVisible);
        MouseRuleRelease(editor, outside);
        Check(RuleOrder(editor).SequenceEqual(["Ошибки сервера", "Медленные ответы", "Самовывоз"]),
            "releasing outside the rule list cancels the draft drag");

        BeginRuleDrag(editor, handle, destination);
        wait(() => indicator.IsVisible);
        KeyRule(editor, Key.Escape, PhysicalKey.Escape);
        MouseRuleRelease(editor, destination);
        Check(editor.IsVisible && !indicator.IsVisible &&
            RuleOrder(editor).SequenceEqual(["Ошибки сервера", "Медленные ответы", "Самовывоз"]),
            "Escape cancels an active drag and keeps the editor open");

        BeginRuleDrag(editor, handle, destination);
        wait(() => indicator.IsVisible);
        MouseRuleRelease(editor, destination);
        wait(() => RuleOrder(editor).SequenceEqual(["Самовывоз", "Ошибки сервера", "Медленные ответы"]));
        Check(ReferenceEquals(nameBox, Find<TextBox>(editor, "JournalColorRuleName")) && handle.IsFocused,
            "mouse reordering moves a rule up and retains its editor and focus");
        KeyRule(editor, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        wait(() => RuleOrder(editor).SequenceEqual(["Ошибки сервера", "Самовывоз", "Медленные ответы"]));
        KeyRule(editor, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        wait(() => RuleOrder(editor).SequenceEqual(["Самовывоз", "Ошибки сервера", "Медленные ответы"]));
        Check(ReferenceEquals(nameBox, Find<TextBox>(editor, "JournalColorRuleName")) && handle.IsFocused,
            "Alt+Down and Alt+Up reorder the same rule with keyboard focus intact");
        var after = RuleRows(editor)[2];
        var below = OwnerPoint(editor, after, new Point(20, after.Bounds.Height - 2));
        BeginRuleDrag(editor, handle, below);
        wait(() => indicator.IsVisible);
        MouseRuleRelease(editor, below);
        wait(() => RuleOrder(editor).SequenceEqual(["Ошибки сервера", "Медленные ответы", "Самовывоз"]));
        Check(nameBox.Text == "Самовывоз", "mouse reordering also moves a rule down");
        KeyRule(editor, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        KeyRule(editor, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        wait(() => RuleOrder(editor).SequenceEqual(["Самовывоз", "Ошибки сервера", "Медленные ответы"]));
    }

    private static void CheckLongRuleDrag(Window editor, Action<Func<bool>> wait)
    {
        var scroll = Find<ScrollViewer>(editor, "JournalColorRulesScroll");
        var rows = RuleRows(editor);
        wait(() => rows.Length == 16 && scroll.Extent.Height > scroll.Viewport.Height);
        var handle = RuleHandle(rows[0]);
        var bottom = OwnerPoint(editor, scroll, new Point(40, scroll.Viewport.Height - 3));
        BeginRuleDrag(editor, handle, bottom);
        wait(() => scroll.Offset.Y > 30);
        MouseRuleRelease(editor, bottom);
        wait(() => Array.IndexOf(RuleOrder(editor), "Самовывоз") >= 8);
        Check(RuleHandle(rows[0]).IsFocused, "dragging in a long list auto-scrolls the rules and retains the moved handle focus");
    }

    private static Point OwnerPoint(Window editor, Control control, Point? position = null) =>
        control.TranslatePoint(position ?? new Rect(control.Bounds.Size).Center, editor)!.Value;

    private static void BeginRuleDrag(Window editor, Control handle, Point destination)
    {
        if (!editor.IsActive) editor.Activate();
        Dispatcher.UIThread.RunJobs();
        editor.UpdateLayout();
        using var rendered = editor.CaptureRenderedFrame();
        var start = OwnerPoint(editor, handle);
        Check(editor.InputHitTest(start) is Visual target && target.GetSelfAndVisualAncestors().Contains(handle),
            "the drag starts at the real handle");
        MouseRulePress(editor, start);
        editor.MouseMove(destination, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
    }

    private static void MouseRulePress(Window editor, Point point)
    {
        editor.MouseMove(point);
        editor.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
    }

    private static void MouseRuleRelease(Window editor, Point point)
    {
        editor.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void KeyRule(TopLevel editor, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        string? symbol = key == Key.Space ? " " : null;
        editor.KeyPress(key, modifiers, physicalKey, symbol);
        if (editor.IsVisible) editor.KeyRelease(key, modifiers, physicalKey, symbol);
    }
}
