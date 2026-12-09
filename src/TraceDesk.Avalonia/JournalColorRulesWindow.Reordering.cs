using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed partial class JournalColorRulesWindow
{
    private readonly ScrollViewer ruleScroll = new()
    {
        Name = "JournalColorRulesScroll", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly Border dropIndicator = new()
    {
        Name = "JournalColorDropIndicator", Height = 2, VerticalAlignment = VerticalAlignment.Top,
        IsVisible = false, IsHitTestVisible = false
    };
    private readonly DispatcherTimer dragScroll = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private Grid? draggedRow;
    private Control? dragHandle;
    private IPointer? dragPointer;
    private Point dragStart;
    private Point dragPosition;
    private int insertion = -1;

    private Grid BuildReorderableList()
    {
        ruleScroll.Content = ruleList;
        dropIndicator.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Accent"));
        dragScroll.Tick += (_, _) => ScrollRuleDrag();
        ruleList.PointerMoved += MoveRuleDrag;
        ruleList.PointerReleased += CompleteRuleDrag;
        ruleList.PointerCaptureLost += (_, _) => ResetRuleDrag();
        ruleList.DetachedFromVisualTree += (_, _) => CancelRuleDrag();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || dragPointer == null) return;
            e.Handled = true;
            CancelRuleDrag();
        }, RoutingStrategies.Tunnel);
        return new Grid { ClipToBounds = true, Children = { ruleScroll, dropIndicator } };
    }

    private Border BuildRuleDragHandle(Grid row, Button choose, JournalColorRule rule)
    {
        var handle = new Border
        {
            Name = "JournalColorRuleDragHandle", Classes = { "columnDragHandle" }, Focusable = true,
            Child = new IconGlyph { Kind = "DragHandle", Width = 16, Height = 18, HorizontalAlignment = HorizontalAlignment.Center }
        };
        SetRuleActionLabel(handle, $"Порядок правила «{rule.Name}»",
            "Перетащить правило или нажать Alt+↑/↓");
        choose.KeyDown += (_, e) => MoveRuleByKey(rule.Id, choose, e);
        handle.KeyDown += (_, e) => MoveRuleByKey(rule.Id, handle, e);
        handle.PointerPressed += (_, e) =>
        {
            if (dragPointer != null || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            handle.Focus(NavigationMethod.Pointer);
            draggedRow = row;
            dragHandle = handle;
            dragStart = dragPosition = e.GetPosition(ruleScroll);
            dragPointer = e.Pointer;
            e.Pointer.Capture(ruleList);
            e.Handled = true;
        };
        return handle;
    }

    private static void SetRuleActionsLabels(Control handle, Control remove, string name)
    {
        SetRuleActionLabel(handle, $"Порядок правила «{name}»", "Перетащить правило или нажать Alt+↑/↓");
        SetRuleActionLabel(remove, $"Удалить правило «{name}»");
    }

    private static void SetRuleActionLabel(Control target, string name, string? tooltip = null)
    {
        AutomationProperties.SetName(target, name);
        ToolTip.SetTip(target, tooltip ?? name);
    }

    private int RuleIndex(Guid id) => rules.FindIndex(rule => rule.Id == id);

    private void MoveRuleByKey(Guid id, Control focus, KeyEventArgs e)
    {
        if (dragPointer != null || e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Up or Key.Down)) return;
        int from = RuleIndex(id);
        MoveRule(from, from + (e.Key == Key.Up ? -1 : 1), focus, NavigationMethod.Tab);
        e.Handled = true;
    }

    private void MoveRule(int from, int to, Control? focus, NavigationMethod method)
    {
        if (from == to || (uint)from >= (uint)rules.Count || (uint)to >= (uint)rules.Count) return;
        var editing = Selected?.Id;
        var rule = rules[from];
        var row = ruleList.Children[from];
        rules.RemoveAt(from);
        rules.Insert(to, rule);
        ruleList.Children.RemoveAt(from);
        ruleList.Children.Insert(to, row);
        selectedIndex = editing.HasValue ? RuleIndex(editing.Value) : -1;
        UpdateSave();
        focus?.Focus(method);
        if (method == NavigationMethod.Tab) focus?.BringIntoView();
    }

    private void MoveRuleDrag(object? sender, PointerEventArgs e)
    {
        if (dragPointer != e.Pointer || draggedRow == null) return;
        dragPosition = e.GetPosition(ruleScroll);
        if (!dragScroll.IsEnabled)
        {
            if (Math.Abs(dragPosition.Y - dragStart.Y) < 4) return;
            draggedRow.Opacity = .55;
            dragScroll.Start();
        }
        ShowRuleDrop();
        e.Handled = true;
    }

    private bool IsInsideRuleList => new Rect(ruleScroll.Bounds.Size).Contains(dragPosition);

    private void ScrollRuleDrag()
    {
        if (!IsInsideRuleList) return;
        double step = dragPosition.Y < 24 ? -12 : dragPosition.Y > ruleScroll.Viewport.Height - 24 ? 12 : 0;
        double offset = Math.Clamp(ruleScroll.Offset.Y + step, 0, Math.Max(0, ruleScroll.Extent.Height - ruleScroll.Viewport.Height));
        if (offset.Equals(ruleScroll.Offset.Y)) return;
        ruleScroll.Offset = new Vector(ruleScroll.Offset.X, offset);
        ShowRuleDrop();
    }

    private void ShowRuleDrop()
    {
        insertion = -1;
        dropIndicator.IsVisible = false;
        if (!IsInsideRuleList || draggedRow == null || ruleList.Children.Count == 0) return;

        double y = dragPosition.Y + ruleScroll.Offset.Y;
        int next = 0;
        while (next < ruleList.Children.Count && y >= ruleList.Children[next].Bounds.Center.Y) next++;
        int index = ruleList.Children.IndexOf(draggedRow);
        if (next == index || next == index + 1) return;
        insertion = next;
        double edge = next == ruleList.Children.Count ? ruleList.Children[^1].Bounds.Bottom :
            next == 0 ? ruleList.Children[0].Bounds.Top :
            (ruleList.Children[next - 1].Bounds.Bottom + ruleList.Children[next].Bounds.Top) / 2;
        var top = Math.Clamp(edge - ruleScroll.Offset.Y - 1, 0, Math.Max(0, ruleScroll.Bounds.Height - dropIndicator.Height));
        dropIndicator.Margin = new Thickness(2, top, 2, 0);
        dropIndicator.IsVisible = true;
    }

    private void CompleteRuleDrag(object? sender, PointerReleasedEventArgs e)
    {
        if (dragPointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        int from = -1;
        if (dragScroll.IsEnabled && draggedRow?.Tag is Guid id)
        {
            dragPosition = e.GetPosition(ruleScroll);
            ShowRuleDrop();
            if (insertion >= 0) from = RuleIndex(id);
        }
        int to = insertion - (insertion > from ? 1 : 0);
        var handle = dragHandle;
        CancelRuleDrag();
        MoveRule(from, to, handle, NavigationMethod.Pointer);
        e.Handled = true;
    }

    private void CancelRuleDrag()
    {
        var pointer = dragPointer;
        ResetRuleDrag();
        if (pointer?.Captured == ruleList) pointer.Capture(null);
    }

    private void ResetRuleDrag()
    {
        if (draggedRow != null) draggedRow.Opacity = 1;
        dragPointer = null;
        draggedRow = null;
        dragHandle = null;
        dragScroll.Stop();
        insertion = -1;
        dropIndicator.IsVisible = false;
    }
}
