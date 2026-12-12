using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class JournalColorRulesWindow : Window
{
    private readonly JournalColorSettings initial;
    private readonly (string Name, string Value)[] palette;
    private readonly List<JournalColorRule> rules;
    private readonly Func<JournalColorSettings, string?> save;
    private readonly CheckBox automatic = new()
    {
        Name = "JournalColorEnabledCheck", Content = "Применять правила подсветки", VerticalAlignment = VerticalAlignment.Center
    };
    private readonly StackPanel ruleList = new() { Name = "JournalColorRulesList", Spacing = 3 };
    private readonly StackPanel ruleEditor = new() { Name = "JournalColorRuleEditor", Spacing = 10 };
    private readonly StackPanel conditions = new() { Name = "JournalColorConditions", Spacing = 6 };
    private readonly TextBlock feedback = ValidationNote("JournalColorFeedback");
    private readonly TextBlock paused = Note("После сохранения правила не будут применяться.");
    private readonly Button apply;
    private readonly Button addRule;
    private readonly Button addCondition;
    private TextBox? nameInput;
    private TextBlock? selectedName;
    private Action? refreshPalette;
    private int selectedIndex;

    internal JournalColorRulesWindow(JournalColorSettings initial, (string Name, string Value)[] palette,
        Exchange? seed, Guid? selected, Func<JournalColorSettings, string?> save)
    {
        this.initial = initial;
        this.palette = palette;
        this.save = save;
        rules = [.. initial.Rules];
        selectedIndex = selected is Guid id ? rules.FindIndex(rule => rule.Id == id) : 0;
        if (seed != null)
        {
            rules.Add(JournalColorRule.FromEntry(seed, palette[0].Value));
            selectedIndex = rules.Count - 1;
        }
        selectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, rules.Count - 1));

        Name = "JournalColorRulesWindow";
        Title = "Автоматическая подсветка";
        Width = 770;
        Height = 535;
        MinWidth = 680;
        MinHeight = 370;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        automatic.HorizontalAlignment = HorizontalAlignment.Left;
        automatic.IsChecked = initial.Enabled;
        AutomationProperties.SetName(automatic, (string)automatic.Content!);
        const string help = "Если снять флажок, правила перестанут применяться после сохранения. Ручные отметки сохранятся.";
        ToolTip.SetTip(automatic, help);
        AutomationProperties.SetHelpText(automatic, help);
        paused.Name = "JournalColorPaused";
        AutomationProperties.SetLiveSetting(paused, AutomationLiveSetting.Polite);
        automatic.IsCheckedChanged += (_, _) => UpdateSave();

        addRule = Button("Добавить правило", AddRule);
        addRule.Name = "JournalColorAddRuleButton";
        var left = new Grid { RowDefinitions = new("Auto,Auto,*"), RowSpacing = 8 };
        Add(left, addRule, 0);
        var orderedPriority = Note("Чем выше правило в списке, тем выше его приоритет.");
        orderedPriority.Name = "JournalColorOrderedPriority";
        Add(left, orderedPriority, 1);
        Add(left, BuildReorderableList(), 2);

        var workspace = new Grid { ColumnDefinitions = new("220,*"), ColumnSpacing = 12 };
        Add(workspace, Panel(left), 0);
        var scroll = new ScrollViewer
        {
            Name = "JournalColorConditionScroll", Padding = new Thickness(0, 0, 4, 0), Content = ruleEditor,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        ruleEditor.SizeChanged += (_, e) => ReflowConditions(e.NewSize.Width);
        addCondition = Button("Добавить условие", AddCondition, icon: "Add");
        addCondition.Name = "JournalColorAddConditionButton";
        addCondition.HorizontalAlignment = HorizontalAlignment.Left;
        Add(workspace, scroll, 0, 1);

        apply = Button("Сохранить", Save, primary: true);
        apply.Name = "JournalColorSaveButton";
        var cancel = Button("Отмена", () => Close());
        cancel.IsCancel = true;
        var actions = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 };
        Add(actions, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { automatic, paused } }, 0);
        Add(actions, Row(cancel, apply), 0, 1);
        var layout = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 12, Margin = new Thickness(14) };
        Add(layout, workspace, 0);
        Add(layout, new StackPanel { Spacing = 6, Children = { feedback, actions } }, 1);
        Content = layout;

        KeyDown += (_, e) =>
        {
            if (!IsSave(e)) return;
            e.Handled = true;
            if (apply.IsEnabled) Save();
        };
        if (Application.Current is App app)
        {
            app.PropertyChanged += OnThemeChanged;
            Closed += (_, _) => app.PropertyChanged -= OnThemeChanged;
        }
        Closed += (_, _) => CancelRuleDrag();
        Opened += (_, _) =>
        {
            if (seed != null && nameInput != null) nameInput.Focus();
            else if (Selected != null) FocusSelectedRule();
            else addRule.Focus();
        };
        RenderSelection();
    }

    private JournalColorRule? Selected => (uint)selectedIndex < (uint)rules.Count ? rules[selectedIndex] : null;

    private void AddRule()
    {
        rules.Add(new(Guid.NewGuid(), "Новое правило", palette[rules.Count % palette.Length].Value, true,
            [new(JournalColorField.Path, JournalColorComparison.Contains, "")]));
        selectedIndex = rules.Count - 1;
        RenderSelection();
        nameInput?.Focus();
        nameInput?.SelectAll();
    }

    private void RemoveRule(Guid id)
    {
        int index = RuleIndex(id);
        if (index < 0) return;
        var editing = Selected?.Id;
        rules.RemoveAt(index);
        int nearby = Math.Min(index, rules.Count - 1);
        selectedIndex = editing.HasValue && editing != id ? RuleIndex(editing.Value) : nearby;
        RenderSelection();
        FocusRule(nearby);
    }

    private void FocusSelectedRule() => FocusRule(selectedIndex);

    private void FocusRule(int index, NavigationMethod method = NavigationMethod.Unspecified)
    {
        if ((uint)index < (uint)ruleList.Children.Count && ruleList.Children[index] is Grid row && row.Children[2] is Button selected)
        {
            selected.Focus(method);
            selected.BringIntoView();
        }
        else addRule.Focus(method);
    }

    private void OnThemeChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != App.CurrentThemeKeyProperty) return;
        foreach (var rule in rules)
            ruleControls[rule.Id].Swatch.Background = new SolidColorBrush(JournalColorPaint.SwatchColor(rule.Color, rule.EffectiveMode));
        refreshPalette?.Invoke();
    }

    private void RenderSelection()
    {
        RenderRuleList();
        RenderEditor();
        UpdateSave();
    }

    private void RenderRuleList()
    {
        ruleList.Children.Clear();
        ruleControls.Clear();
        selectedName = null;
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            var enabled = new CheckBox { IsChecked = rule.Enabled, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(enabled, $"Включить правило {rule.Name}");
            var swatch = Swatch();
            swatch.Background = new SolidColorBrush(JournalColorPaint.SwatchColor(rule.Color, rule.EffectiveMode));
            var name = Label(rule.Name);
            void UpdateAppearance()
            {
                bool active = enabled.IsChecked == true;
                name.Classes.Set("muted", !active);
                swatch.Opacity = active ? 1 : .5;
            }
            UpdateAppearance();
            enabled.IsCheckedChanged += (_, _) =>
            {
                int index = RuleIndex(rule.Id);
                if (index < 0) return;
                rules[index] = rules[index] with { Enabled = enabled.IsChecked == true };
                UpdateAppearance();
                UpdateSave();
            };
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var invalid = ValidationNote("JournalColorRuleError", "!");
            invalid.FontWeight = FontWeight.Bold;
            invalid.VerticalAlignment = VerticalAlignment.Center;
            var content = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 7 };
            Add(content, swatch, 0);
            Add(content, name, 0, 1);
            Add(content, invalid, 0, 2);
            var choose = new Button
            {
                Name = "JournalColorChooseRule", Content = content, Classes = { "tool", "journalColorChooseRule" },
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 3),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var line = new Grid
            {
                Tag = rule.Id, Background = Brushes.Transparent, Classes = { "journalColorEditorRule" },
                ColumnDefinitions = new("22,Auto,*,24"), ColumnSpacing = 3
            };
            if (i == selectedIndex)
            {
                line.Classes.Add("selected");
                line.Bind(Grid.BackgroundProperty, new DynamicResourceExtension("JournalHighlight"));
                selectedName = name;
            }
            AutomationProperties.SetName(choose, rule.Name);
            ruleControls[rule.Id] = (choose, invalid, swatch);
            choose.Click += (_, _) =>
            {
                int index = RuleIndex(rule.Id);
                if (index < 0 || index == selectedIndex) return;
                selectedIndex = index;
                RenderSelection();
                FocusSelectedRule();
            };
            var handle = BuildRuleDragHandle(line, choose, rule);
            var remove = IconButton("Close", $"Удалить правило «{rule.Name}»", () => RemoveRule(rule.Id), 13);
            remove.Name = "JournalColorRemoveRule";
            remove.Classes.Add("journalColorRemoveRule");
            remove.Width = 24;
            remove.Height = 26;
            remove.MinHeight = 0;
            remove.BorderThickness = new Thickness(0);
            Add(line, handle, 0);
            Add(line, enabled, 0, 1);
            Add(line, choose, 0, 2);
            Add(line, remove, 0, 3);
            ruleList.Children.Add(line);
        }
    }

    private void RenderEditor()
    {
        refreshPalette = null;
        nameInput = null;
        nameError = null;
        conditionRows.Clear();
        ruleEditor.Children.Clear();
        if (Selected is not { } rule)
        {
            ruleEditor.Children.Add(Note("Добавьте правило для автоматической подсветки."));
            return;
        }

        var input = nameInput = Input(rule.Name, "Название");
        input.Name = "JournalColorRuleName";
        input.TextChanging += (_, _) =>
        {
            if (Selected is not { } current) return;
            string value = input.Text?.Trim() ?? "";
            rules[selectedIndex] = current with { Name = value };
            if (selectedName != null) selectedName.Text = value.Length == 0 ? "Без названия" : value;
            if (ruleList.Children[selectedIndex] is Grid row)
            {
                AutomationProperties.SetName(row.Children[1], $"Включить правило {value}");
                AutomationProperties.SetName(row.Children[2], value);
                SetRuleActionsLabels(row.Children[0], row.Children[3], value);
            }
            UpdateSave();
        };
        var schemeColor = new SolidColorBrush(Color.Parse(rule.Color));
        var textColor = new SolidColorBrush();
        var color = BuildColorPicker(rule.Color, textColor, value =>
        {
            if (Selected is not { } current) return;
            rules[selectedIndex] = current with { Color = value };
            schemeColor.Color = Color.Parse(value);
            UpdateSave();
        });

        var fields = new Grid { ColumnDefinitions = new("*,Auto,74"), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 10 };
        var nameField = Field("Название", input);
        nameError = ValidationNote("JournalColorNameError");
        nameField.Children.Add(nameError);
        var mode = BuildModePicker(rule, schemeColor, textColor);
        mode.MinWidth = 198;
        var modeField = Field("Выделение", mode);
        var colorField = Field("Цвет", color);
        Add(fields, nameField, 0);
        Add(fields, modeField, 0, 1);
        Add(fields, colorField, 0, 2);
        bool compactFields = false;
        fields.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 380;
            if (compact == compactFields) return;
            compactFields = compact;
            fields.ColumnDefinitions = new(compact ? "*,74" : "*,Auto,74");
            fields.RowSpacing = compact ? 8 : 0;
            mode.MinWidth = compact ? 0 : 198;
            Grid.SetRow(modeField, compact ? 1 : 0);
            Grid.SetColumn(modeField, compact ? 0 : 1);
            Grid.SetColumnSpan(modeField, compact ? 2 : 1);
            Grid.SetColumn(colorField, compact ? 1 : 2);
            fields.Children.Move(compact ? 1 : 2, compact ? 2 : 1);
        };
        ruleEditor.Children.Add(fields);
        string[] matchOptions = ["Выполняются все условия", "Выполняется любое условие"];
        var match = Choices(matchOptions, matchOptions[rule.MatchAny ? 1 : 0], "Условия применения правила");
        match.Name = "JournalColorMatch";
        match.HorizontalAlignment = HorizontalAlignment.Left;
        match.SelectionChanged += (_, _) =>
        {
            if (match.SelectedIndex < 0 || Selected is not { } current || current.Id != rule.Id) return;
            rules[selectedIndex] = current with { MatchAny = match.SelectedIndex == 1 };
            UpdateSave();
        };
        ruleEditor.Children.Add(match);
        ruleEditor.Children.Add(missingConditions);
        ruleEditor.Children.Add(conditions);
        ruleEditor.Children.Add(addCondition);
        RenderConditions();
    }

    private void UpdateSave()
    {
        UpdateValidation();
        bool valid = rules.All(rule => rule.IsValid);
        apply.IsEnabled = valid && (automatic.IsChecked != initial.Enabled || !rules.SequenceEqual(initial.Rules));
        paused.IsVisible = automatic.IsChecked != true;
        feedback.Text = valid ? null : "Исправьте отмеченные правила.";
        feedback.IsVisible = !valid;
    }

    private void Save()
    {
        if (!apply.IsEnabled) return;
        var error = save(new() { Enabled = automatic.IsChecked == true, Rules = rules.ToArray() });
        if (error == null) Close();
        else
        {
            feedback.Text = error;
            feedback.IsVisible = true;
        }
    }

    private static Border Swatch() => new()
    {
        Width = 12, Height = 12, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center
    };

    private static string FieldLabel(JournalColorField field) => field switch
    {
        JournalColorField.Host => "Хост",
        JournalColorField.Path => "Путь",
        JournalColorField.Url => "URL",
        JournalColorField.Method => "Метод",
        JournalColorField.Status => "Статус",
        JournalColorField.Duration => "Длительность",
        JournalColorField.RequestBody => "Тело запроса",
        JournalColorField.ResponseBody => "Тело ответа",
        JournalColorField.RequestHeaders => "Заголовки запроса",
        JournalColorField.ResponseHeaders => "Заголовки ответа",
        _ => ""
    };

    private static string ComparisonLabel(JournalColorComparison comparison) => comparison switch
    {
        JournalColorComparison.Equals => "равно",
        JournalColorComparison.Contains => "содержит",
        JournalColorComparison.DoesNotContain => "не содержит",
        JournalColorComparison.DoesNotEqual => "не равно",
        JournalColorComparison.GreaterThan => "больше",
        JournalColorComparison.LessThan => "меньше",
        _ => ""
    };
}
