using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ToolRuleList
{
    private readonly Button create, change, delete;
    private readonly Button? duplicate;
    private readonly ComboBox? cacheScope;
    private bool updatingScope;
    private readonly string columns;

    internal ToolRuleList(RuleEngine engine, RuleTool kind, Action<Rule?> edit)
    {
        this.engine = engine;
        this.kind = kind;
        InitializeComponent();
        columns = kind is RuleTool.Scripts or RuleTool.Cache ? "90,*,85,*,200" : "90,*,85,*,148";
        Head.ColumnDefinitions = new ColumnDefinitions(columns);
        ConfigureLabels();
        Power.Click += (_, _) => Save(set => SetToolEnabled(set, kind, Power.IsChecked == true));
        if (kind == RuleTool.Cache)
        {
            Power.MinWidth = 0;
            cacheScope = Choices(["Все хосты", "По правилам"], "Все хосты", "Область отключения кэша");
            cacheScope.SelectionChanged += (_, _) =>
            {
                if (!updatingScope && cacheScope.SelectedIndex >= 0)
                    Save(set => set.CacheBypass.AllHosts = cacheScope.SelectedIndex == 0);
            };
            PowerBar.Children.Add(cacheScope);
        }
        create = Button("Создать правило", () => edit(null), true, "Add");
        change = Button("Изменить", () => { if (Rows.SelectedItem is Rule rule) edit(rule); }, icon: "Edit");
        delete = Button("Удалить", null, icon: "Clear");
        delete.Click += async (_, _) =>
        {
            if (Rows.SelectedItem is not Rule rule || TopLevel.GetTopLevel(this) is not Window owner) return;
            if (!await ConfirmDelete(owner, rule)) return;
            int index = Rows.SelectedIndex;
            if (Rows.SelectedItem is not Rule current || current.Id != rule.Id) return;
            var next = Rows.Items.ElementAtOrDefault(index + 1) ?? Rows.Items.ElementAtOrDefault(index - 1);
            Remove(rule, (next as Rule)?.Id);
            if (Rows.SelectedIndex < 0) create.Focus();
        };
        Actions.Children.AddRange([create, change]);
        if (kind == RuleTool.Scripts)
        {
            duplicate = Button("Дублировать", () => { if (Rows.SelectedItem is ScriptRule script) Duplicate(script); }, icon: "Copy");
            Actions.Children.Add(duplicate);
            InstallScriptReorder();
        }
        Actions.Children.Add(delete);
        Rows.ItemTemplate = new FuncDataTemplate<Rule>((rule, _) => rule == null ? null : MakeRow(rule));
        Rows.SelectionChanged += (_, _) => UpdateActions();
        Rows.DoubleTapped += (_, e) =>
        {
            if (e.Source is not Visual source || source.FindAncestorOfType<CheckBox>(true) != null) return;
            if (RowAt(source)?.Content is Rule rule) edit(rule);
        };
        Rows.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Rows.SelectedItem is not Rule rule) return;
            if (rule is ScriptRule && e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down)
            {
                int target = Rows.SelectedIndex + (e.Key == Key.Up ? -1 : 1);
                if (Rows.Items.ElementAtOrDefault(target) is ScriptRule other) MoveScript(rule.Id, other.Id);
                e.Handled = true;
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter) edit(rule);
            else if (e.Key == Key.Space) SetEnabled(rule, !rule.Enabled);
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Head.SizeChanged += (_, _) => SizeColumns(Head);
        SizeChanged += (_, _) =>
        {
            bool narrow = Bounds.Width <= (kind is RuleTool.Scripts or RuleTool.Cache ? 810 : 740);
            Grid.SetColumn(HintFrame, narrow ? 0 : 1);
            Grid.SetRow(HintFrame, narrow ? 1 : 0);
            Grid.SetColumnSpan(HintFrame, narrow ? 2 : 1);
            HintFrame.BorderThickness = new Thickness(narrow ? 0 : 1, 0, 0, 0);
            HintFrame.Padding = new Thickness(narrow ? 41 : 17, 0, 0, 0);
            Grid.SetColumn(Actions, narrow ? 0 : 1);
            Grid.SetRow(Actions, narrow ? 1 : 0);
            Grid.SetColumnSpan(Actions, narrow ? 2 : 1);
            Toolbar.RowSpacing = narrow ? 7 : 0;
            Toolbar.Margin = narrow ? new Thickness(8, 10) : new Thickness(14, 0);
        };
        Refresh(engine.Read());
    }

    private void ConfigureLabels()
    {
        (Heading.Text, DetailHeader.Text, EmptyIcon.Kind, EmptyHint.Text) = kind switch
        {
            RuleTool.Breakpoints => ("Правила брейкпоинтов", "Этап паузы", "Pause",
                "Укажите метод и URL запроса, затем выберите, на каком этапе остановить обмен."),
            RuleTool.Maps => ("Правила локальной подмены", "HTTP-статус", "Map",
                "Укажите метод и URL запроса, затем задайте статус и содержимое ответа."),
            RuleTool.Scripts => ("Правила скриптов", "Режим URL", "Script",
                "Укажите метод и URL запроса, затем настройте обработку запроса или ответа."),
            RuleTool.Cache => ("Правила отключения кэша", "Режим URL", "StorageOff",
                "Создайте правило для хоста или запроса и выберите «По правилам»."),
            _ => ("Правила задержки", "Задержка ответа", "Clock",
                "Укажите в новом правиле метод и URL запроса, а также время задержки ответа.")
        };
        if (kind == RuleTool.Breakpoints) AddressHeader.Text = "Адрес запроса";
        if (kind == RuleTool.Cache) AddressHeader.Text = "Хост или URL запроса";
        AutomationProperties.SetName(Rows, Heading.Text);
        AutomationProperties.SetName(Power, kind == RuleTool.Delays ? "Задержка ответов" : Title(kind));
        PriorityHint.Text = kind switch
        {
            RuleTool.Cache => "Только GET и HEAD. Для HTTPS нужна расшифровка. Если браузер уже сохранил файл, один раз обновите страницу без кэша.",
            RuleTool.Breakpoints => "На каждом этапе паузы срабатывает первое подходящее отмеченное правило.",
            RuleTool.Scripts => "Выполняется первый подходящий скрипт из отмеченных. Чтобы изменить порядок, перетащите строку или нажмите Alt+↑ / Alt+↓.",
            _ => "Если запрос подходит под несколько отмеченных правил, сработает первое в списке."
        };
    }

    private void UpdateActions()
    {
        change.IsEnabled = delete.IsEnabled = Rows.SelectedItem is Rule;
        if (duplicate != null) duplicate.IsEnabled = Rows.SelectedItem is ScriptRule;
    }

    internal void Refresh(RuleSet set, string? selected = null)
    {
        bool on = ToolEnabled(set, kind);
        var rules = Rules(set, kind).ToArray();
        int count = rules.Count(r => r.Enabled);
        Power.IsChecked = on;
        var (state, target, inactive, none) = kind switch
        {
            RuleTool.Maps => (on ? "Локальная подмена включена" : "Локальная подмена выключена",
                "локальную подмену", "локальную подмену", "Ответы не подменяются."),
            RuleTool.Breakpoints => (on ? "Брейкпоинты включены" : "Брейкпоинты выключены",
                "брейкпоинты", "брейкпоинты", "Обмен не приостанавливается."),
            RuleTool.Scripts => (on ? "Скрипты включены" : "Скрипты выключены",
                "скрипты", "скрипты", "Скрипты не выполняются."),
            RuleTool.Cache => (on ? "Обход кэша включён" : "Обход кэша выключен",
                "обход кэша", "обход кэша", "Кэш работает как обычно."),
            _ => (on ? "Задержка ответов включена" : "Задержка ответов выключена",
                "задержку ответов", "задержку", "Ответы передаются без задержки.")
        };
        Power.Content = state;
        ToolTip.SetTip(Power, (on ? "Выключить " : "Включить ") + target);
        HintFrame.IsVisible = rules.Length > 0;
        Hint.Text = count == 0 ? "Нет отмеченных правил. " + none
            : on ? "Метод и URL запроса должны совпасть с одним из отмеченных правил."
            : $"Отмеченные правила начнут действовать, когда вы включите {inactive}.";
        CountLabel.Text = rules.Length == 0 ? "" : $"Отмечено {count} из {rules.Length}";
        if (cacheScope != null)
        {
            updatingScope = true;
            cacheScope.SelectedIndex = set.CacheBypass.AllHosts ? 0 : 1;
            updatingScope = false;
            HintFrame.IsVisible = true;
            if (set.CacheBypass.AllHosts)
                Hint.Text = on ? "Кэш отключён для всех хостов. Список правил не учитывается."
                    : "При включении кэш будет отключён для всех хостов.";
            else if (count > 0 && on) Hint.Text = "Кэш отключён только для запросов, подходящих под отмеченные правила.";
        }
        Priority.IsVisible = kind == RuleTool.Cache || count >= 2;
        Empty.IsVisible = rules.Length == 0;
        Rows.IsVisible = rules.Length > 0;
        bool focusSelection = Rows.IsKeyboardFocusWithin || selected != null;
        selected ??= (Rows.SelectedItem as Rule)?.Id;
        Rows.ItemsSource = rules;
        Rows.SelectedItem = rules.FirstOrDefault(r => r.Id == selected) ?? rules.FirstOrDefault();
        UpdateActions();
        if (focusSelection) FocusSelection();
    }

    private void FocusSelection()
    {
        if (Rows.SelectedIndex < 0) create.Focus();
        else
        {
            Rows.ScrollIntoView(Rows.SelectedIndex);
            Dispatcher.UIThread.Post(() =>
            {
                if (Rows.IsEffectivelyVisible && Rows.SelectedIndex >= 0)
                    Rows.ContainerFromIndex(Rows.SelectedIndex)?.Focus();
            }, DispatcherPriority.Loaded);
        }
    }

    private static void SizeColumns(Grid grid) =>
        grid.ColumnDefinitions[1].Width = new GridLength(Math.Round(grid.Bounds.Width * .23));

    private Grid MakeRow(Rule rule)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), Classes = { "ruleRow" } };
        grid.SizeChanged += (_, _) => SizeColumns(grid);
        var check = new CheckBox { IsChecked = rule.Enabled, Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(8, 6, 2, 6) };
        AutomationProperties.SetName(check, $"Правило «{rule.Name}» включено");
        ToolTip.SetTip(check, $"{(rule.Enabled ? "Отключить" : "Включить")} правило «{rule.Name}»");
        check.Click += (_, _) => SetEnabled(rule, check.IsChecked == true);
        Add(grid, check, 0);
        Cell(1, rule.Name);
        Cell(2, rule.Method, rule.Method switch { "GET" => "JsonLiteral", "POST" => "JsonKey", _ => "Ink" });
        if (rule is CacheRule cache)
        {
            Cell(3, cache.Pattern);
            Cell(4, cache.MatchKind == "Host" ? "Хост" : MatchLabel(cache.MatchKind));
        }
        else if (rule is ScriptRule script)
        {
            Cell(3, script.Pattern);
            Cell(4, MatchLabel(script.MatchKind));
        }
        else if (rule is EndpointRule endpoint)
        {
            string address = endpoint is BreakpointRule bp ? bp.Address : endpoint.UrlExpression;
            string mode = endpoint.Pattern != null ? MatchLabel(endpoint.MatchKind)
                : endpoint is BreakpointRule ? "Хост и путь" : "Регулярное выражение";
            Cell(3, address, tip: mode + " · " + address);
            Cell(4, endpoint switch
            {
                BreakpointRule pause => pause.Stage switch { "Request" => "Запрос", "Response" => "Ответ", _ => "Оба" },
                MapRule map => map.Status.ToString(CultureInfo.InvariantCulture),
                DelayRule delay => delay.DelayMs.ToString("N0", CultureInfo.InvariantCulture).Replace(',', '\u202f') + " мс",
                _ => throw new ArgumentOutOfRangeException(nameof(rule))
            });
        }
        return grid;

        static string MatchLabel(string mode)
        {
            int index = Array.IndexOf(MatchModes, mode);
            return index < 0 ? mode : MatchLabels[index];
        }

        void Cell(int column, string text, string brush = "Ink", string? tip = null)
        {
            var cell = Label(text);
            cell.TextTrimming = TextTrimming.CharacterEllipsis;
            cell.Margin = new Thickness(12, 0, column == 4 ? 17 : 12, 0);
            if (column == 4) cell.TextAlignment = TextAlignment.Right;
            if (column == 2) cell.FontSize = 12;
            if (column is 2 or 4) cell.FontWeight = FontWeight.SemiBold;
            cell.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(rule.Enabled ? brush : "Muted"));
            ToolTip.SetTip(cell, tip ?? text);
            Add(grid, cell, 0, column);
        }
    }

    private static Task<bool> ConfirmDelete(Window owner, Rule rule)
    {
        var dialog = new Window
        {
            Title = "Удалить правило?", Width = Math.Min(516, owner.Bounds.Width * .96),
            SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var cancel = Button("Отмена", () => dialog.Close(false));
        cancel.IsCancel = true;
        var buttons = Row(cancel, Button("Удалить", () => dialog.Close(true), true));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 18, Children = { Note(rule.Name), buttons } };
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog.ShowDialog<bool>(owner);
    }
}
