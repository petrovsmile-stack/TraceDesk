using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed class JournalColorToggles : Grid
{
    private const double Diameter = 15;
    private const double Step = Diameter * 0.4;
    private const string Title = "Переключатели цветовых правил";
    private readonly Canvas compactDots = new()
    {
        Name = "JournalColorTogglesStrip", Height = Diameter, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock remainder = new()
    {
        Name = "JournalColorTogglesRemainder", FontSize = 11, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly UniformGrid choices = new()
    {
        Name = "JournalColorQuickChoices", Columns = 2, ColumnSpacing = 6, RowSpacing = 6
    };
    private readonly TextBlock error = ToolEditorUi.Note();
    private readonly Button trigger = new() { Name = "JournalColorTogglesTrigger", Classes = { "tool", "command" } };
    private readonly Popup popup;
    private readonly List<CircleMark> dots = [];
    private readonly List<RuleToggle> toggles = [];
    private JournalColorRule[] rules = [];
    private Window? popupOwner;
    private int capacity = 4;

    public JournalColorToggles()
    {
        AutomationProperties.SetName(trigger, Title);
        AutomationProperties.SetItemStatus(trigger, "Свёрнуто");
        ToolTip.SetTip(trigger, Title);

        var title = ToolEditorUi.Label("Цветовые правила");
        title.FontWeight = FontWeight.SemiBold;
        error.Name = "JournalColorQuickError";
        error.IsVisible = false;
        error.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Error"));
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        var scroll = new ScrollViewer
        {
            Name = "JournalColorQuickScroll", Content = choices, MaxHeight = 226,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var body = new StackPanel { Width = 352, Spacing = 7, Children = { title, scroll, error } };
        var surface = ToolEditorUi.Panel(body);
        popup = new Popup
        {
            Name = "JournalColorQuickPopup", PlacementTarget = trigger, Placement = PlacementMode.BottomEdgeAlignedRight,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            VerticalOffset = 4, Child = surface, ShouldUseOverlayLayer = true
        };
        AutomationProperties.SetName(surface, Title);
        popup.Opened += (_, _) =>
        {
            trigger.Classes.Add("active");
            AutomationProperties.SetItemStatus(trigger, "Развёрнуто");
            if (TopLevel.GetTopLevel(trigger) is Window window)
            {
                popupOwner = window;
                window.AddHandler(PointerPressedEvent, DismissOnOutsidePress, RoutingStrategies.Tunnel);
                window.AddHandler(KeyDownEvent, HandleEscape, RoutingStrategies.Tunnel);
                window.Deactivated += OnOwnerDeactivated;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (popup.IsOpen) toggles.FirstOrDefault()?.Button.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Input);
        };
        popup.Closed += (_, _) =>
        {
            if (popupOwner is { } window)
            {
                window.RemoveHandler(PointerPressedEvent, DismissOnOutsidePress);
                window.RemoveHandler(KeyDownEvent, HandleEscape);
                window.Deactivated -= OnOwnerDeactivated;
                popupOwner = null;
            }
            trigger.Classes.Remove("active");
            AutomationProperties.SetItemStatus(trigger, "Свёрнуто");
        };
        DetachedFromVisualTree += (_, _) => Dismiss();
        trigger.Click += (_, _) =>
        {
            if (popup.IsOpen) CloseAndFocus();
            else if (IsVisible)
            {
                ShowError(null);
                UpdateChoices();
                popup.IsOpen = true;
            }
        };

        var strip = ToolEditorUi.Row(compactDots, remainder);
        strip.Spacing = 4;
        trigger.Content = strip;
        Children.Add(trigger);
        Children.Add(popup);
        UpdateCompact();
    }

    internal Func<Guid, string?>? ToggleRule { get; set; }

    internal void Update(JournalColorSettings settings)
    {
        rules = settings.Rules;
        bool showStack = settings.Enabled && rules.Length != 0;
        if (!showStack) Dismiss();
        IsVisible = showStack;
        if (popup.IsOpen) UpdateChoices();
        UpdateCompact();
    }

    private void UpdateChoices()
    {
        if (toggles.Count != rules.Length || !toggles.Select(toggle => toggle.Id).SequenceEqual(rules.Select(rule => rule.Id)))
        {
            choices.Children.Clear();
            toggles.Clear();
            foreach (var rule in rules)
            {
                var toggle = new RuleToggle(rule.Id, Flip);
                toggles.Add(toggle);
                choices.Children.Add(toggle.Button);
            }
        }
        var duplicateIds = rules.GroupBy(rule => (rule.Name, JournalColorPaint.SwatchColor(rule.Color, rule.EffectiveMode)))
            .Where(group => group.Count() > 1).SelectMany(group => group).Select(rule => rule.Id).ToHashSet();
        for (int i = 0; i < rules.Length; i++) toggles[i].Update(rules[i], i + 1, duplicateIds.Contains(rules[i].Id));
    }

    internal void UpdateCapacity(double windowWidth)
    {
        int next = windowWidth >= 1100 ? 6 : 4;
        if (capacity == next) return;
        capacity = next;
        UpdateCompact();
    }

    internal void Dismiss() => popup.IsOpen = false;

    private void UpdateCompact()
    {
        int visible = Math.Min(capacity, rules.Length);
        if (dots.Count != visible)
        {
            compactDots.Children.Clear();
            dots.Clear();
            for (int i = 0; i < visible; i++)
            {
                var dot = new CircleMark(Diameter, "JournalToolbarSurface") { ZIndex = visible - i };
                Canvas.SetLeft(dot, i * Step);
                compactDots.Children.Add(dot);
                dots.Add(dot);
            }
            compactDots.Width = visible == 0 ? 0 : Diameter + Step * (visible - 1);
        }
        for (int i = 0; i < visible; i++) dots[i].Update(rules[i]);
        int hidden = rules.Length - visible;
        remainder.IsVisible = hidden != 0;
        remainder.Text = hidden == 0 ? "" : $"+{hidden}";
    }

    private void HandleEscape(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !popup.IsOpen) return;
        e.Handled = true;
        CloseAndFocus();
    }

    private void DismissOnOutsidePress(object? sender, PointerPressedEventArgs e)
    {
        // The trigger must receive the original click to close a second time without reopening.
        if (e.Source is Visual source && source.GetSelfAndVisualAncestors().Any(
                ancestor => ReferenceEquals(ancestor, trigger) || ReferenceEquals(ancestor, popup.Child)))
            return;
        Dismiss();
    }

    private void OnOwnerDeactivated(object? sender, EventArgs e) => Dismiss();

    private void CloseAndFocus()
    {
        popup.IsOpen = false;
        trigger.Focus();
    }

    private void Flip(Guid id)
    {
        string? failure = ToggleRule?.Invoke(id);
        // A ToggleButton toggles before Click; reflect the saved value even if writing the settings failed.
        int index = Array.FindIndex(rules, rule => rule.Id == id);
        if (index >= 0) toggles[index].Button.IsChecked = rules[index].Enabled;
        ShowError(failure);
    }

    private void ShowError(string? failure)
    {
        error.Text = failure ?? "";
        error.IsVisible = failure != null;
    }

    private sealed class RuleToggle
    {
        private readonly CircleMark dot = new(16, "SurfaceAlt");
        private readonly TextBlock label = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock positionLabel = new()
        {
            Name = "JournalColorQuickPosition", FontSize = 11, VerticalAlignment = VerticalAlignment.Center
        };
        private readonly TextBlock tooltip = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };

        internal Guid Id { get; }
        internal ToggleButton Button { get; }

        internal RuleToggle(Guid id, Action<Guid> flip)
        {
            Id = id;
            var content = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 5 };
            ToolEditorUi.Add(content, dot, 0);
            ToolEditorUi.Add(content, label, 0, 1);
            ToolEditorUi.Add(content, positionLabel, 0, 2);
            Button = new ToggleButton
            {
                MinWidth = 34, MinHeight = 34, Content = content, Padding = new Thickness(7, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Classes = { "journalColorQuickRule" }
            };
            label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Ink"));
            positionLabel.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Muted"));
            ToolTip.SetTip(Button, tooltip);
            ToolTip.SetPlacement(Button, PlacementMode.BottomEdgeAlignedLeft);
            Button.Click += (_, _) => flip(Id);
            Button.GotFocus += (_, e) =>
            {
                if (e.NavigationMethod != NavigationMethod.Pointer && label.TextLayout.TextLines.Any(line => line.HasCollapsed))
                    ToolTip.SetIsOpen(Button, true);
            };
            Button.LostFocus += (_, _) => ToolTip.SetIsOpen(Button, false);
        }

        internal void Update(JournalColorRule rule, int position, bool duplicate)
        {
            dot.Update(rule);
            label.Text = rule.Name;
            positionLabel.Text = duplicate ? $"#{position}" : null;
            positionLabel.IsVisible = duplicate;
            Button.IsChecked = rule.Enabled;
            var status = rule.Enabled ? "Включено" : "Выключено";
            AutomationProperties.SetName(Button, $"{position}. {rule.Name}");
            AutomationProperties.SetItemStatus(Button, status);
            tooltip.Text = $"{position}. {rule.Name} · {status}";
        }
    }

    private sealed class CircleMark : Grid
    {
        private readonly Ellipse circle = new() { Name = "JournalColorDot" };

        internal CircleMark(double diameter, string surface)
        {
            Width = Height = diameter;
            VerticalAlignment = VerticalAlignment.Center;
            IsHitTestVisible = false;
            var underlay = new Ellipse { Margin = new Thickness(-1) };
            underlay.Bind(Shape.FillProperty, new DynamicResourceExtension(surface));
            Children.Add(underlay);
            Children.Add(circle);
        }

        internal void Update(JournalColorRule rule)
        {
            var color = new SolidColorBrush(JournalColorPaint.SwatchColor(rule.Color, rule.EffectiveMode));
            circle.Fill = rule.Enabled ? color : Brushes.Transparent;
            circle.Stroke = rule.Enabled ? null : color;
            circle.StrokeThickness = rule.Enabled ? 0 : 2;
        }
    }
}
