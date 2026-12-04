using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class ProxymanImportOptions : Grid
{
    internal ProxymanProfile Profile { get; }
    internal CheckBox Breakpoints { get; }
    internal CheckBox Scripts { get; }
    internal CheckBox Maps { get; }
    internal CheckBox Pinned { get; }
    internal CheckBox Include { get; }
    internal CheckBox Exclude { get; }
    internal CheckBox Https { get; }
    internal CheckBox Port { get; }
    internal CheckBox Wrap { get; }
    internal HashSet<string> SkippedMaps { get; } = [];
    private readonly Dictionary<ProxymanProfile.ImportNotice, string> converted = new(ReferenceEqualityComparer.Instance);
    private readonly StackPanel categories = new() { Spacing = 5 };
    private readonly TextBlock summary = Note();
    internal bool HasSelection => categories.Children.OfType<CheckBox>().Any(c => c.IsEnabled && c.IsChecked == true);

    internal IEnumerable<string> Hosts(ProxymanProfile.HostList list)
    {
        var original = list switch
        {
            ProxymanProfile.HostList.Include => Profile.Included,
            ProxymanProfile.HostList.Exclude => Profile.Excluded,
            _ => Profile.Pinned
        };
        return original.Union(converted.Where(p => p.Key.Destination == list).Select(p => p.Value), StringComparer.OrdinalIgnoreCase);
    }

    internal ProxymanImportOptions(ProxymanProfile profile, Action reload)
    {
        Profile = profile;
        categories.Children.Add(Heading("Что импортировать"));
        categories.Children.Add(Note("Списки объединятся. Уже добавленные правила сохранятся."));
        Breakpoints = Category("Брейкпоинты", profile.Breakpoints.Count, profile.BreakpointsEnabled);
        Scripts = Category("Скрипты", profile.Scripts.Count, profile.ScriptsEnabled);
        Maps = Category("Локальные подмены", profile.Maps.Count, profile.MapsEnabled);
        Pinned = Category("Закреплённые хосты", profile.Pinned.Count);
        Include = Category("Включать в журнал", profile.Included.Count, profile.IncludeEnabled);
        Exclude = Category("Исключать из журнала", profile.Excluded.Count, profile.ExcludeEnabled);
        Https = Category("Хосты для расшифровки HTTPS", profile.Https.Count);
        Port = Choice($"Порт локального прокси · {profile.Port}", profile.Port.HasValue);
        Wrap = Choice($"Перенос строк · {(profile.Wrap == true ? "включён" : "выключен")}", profile.Wrap.HasValue);
        if (profile.Scripts.Count > 0) categories.Children.Add(Note("Скрипты Proxyman выполняются для разрешённых локальных и демонстрационных адресов TraceDesk."));
        Children.Add(Scroll(categories));
        if (profile.Warnings.Count == 0) return;

        ColumnDefinitions = new("2*,12,3*");
        var report = new StackPanel { Spacing = 12 };
        report.Children.Add(Heading($"Замечания ({profile.Warnings.Count})"));
        report.Children.Add(summary);
        foreach (var notice in profile.Warnings) report.Children.Add(NoticeRow(notice, reload));
        var scroll = Scroll(report);
        SetColumn(scroll, 2);
        Children.Add(scroll);
        foreach (var category in new[] { Include, Exclude, Pinned, Maps })
            category.IsCheckedChanged += (_, _) => UpdateSummary();
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        int hosts = converted.Keys.Count(n => HostCategory(n.Destination!.Value).IsChecked == true);
        int maps = Profile.Warnings.Count(n => n.MapId != null && Maps.IsChecked == true && !SkippedMaps.Contains(n.MapId));
        int errors = Profile.Warnings.Count(n => n.Result == ProxymanProfile.Outcome.ReadError);
        summary.Text = $"Будут пропущены: {Profile.Warnings.Count - hosts - maps - errors} · С преобразованием: {hosts + maps}"
            + (errors == 0 ? "" : $" · Ошибки чтения: {errors}");
    }

    private CheckBox HostCategory(ProxymanProfile.HostList list) => list switch
    {
        ProxymanProfile.HostList.Include => Include, ProxymanProfile.HostList.Exclude => Exclude, _ => Pinned
    };

    private Control NoticeRow(ProxymanProfile.ImportNotice notice, Action reload)
    {
        var row = new StackPanel { Spacing = 4 };
        row.Children.Add(Heading(notice.Category));
        row.Children.Add(new SelectableTextBlock { Text = notice.Entry, TextWrapping = TextWrapping.Wrap });
        row.Children.Add(Note(notice.Reason));
        var state = Note();
        row.Children.Add(state);
        if (notice.Destination is { } list)
        {
            var category = HostCategory(list);
            var box = Input(notice.SuggestedHost ?? "", "Точное имя хоста");
            box.Watermark = "Введите точное имя хоста";
            row.Children.Add(Note(list == ProxymanProfile.HostList.Pinned ? "Будет закреплён указанный хост." :
                "После преобразования условие охватит все запросы указанного хоста, на любом порту и пути."));
            row.Children.Add(box);
            var actions = new WrapPanel();
            var convert = Button("Преобразовать в хост", () =>
            {
                if (ProxymanProfile.Host(box.Text) is not { } host) return;
                converted[notice] = host;
                RefreshCategory(category, Hosts(list).Count());
                category.IsChecked = true;
                UpdateState();
                UpdateSummary();
            });
            convert.Margin = new Thickness(0, 0, 4, 0);
            actions.Children.Add(convert);
            actions.Children.Add(Button("Пропустить", () =>
            {
                converted.Remove(notice);
                RefreshCategory(category, Hosts(list).Count());
                UpdateState();
                UpdateSummary();
            }));
            row.Children.Add(actions);
            box.TextChanged += (_, _) => convert.IsEnabled = ProxymanProfile.Host(box.Text) != null;
            convert.IsEnabled = ProxymanProfile.Host(box.Text) != null;
            category.IsCheckedChanged += (_, _) => UpdateState();
            UpdateState();
            void UpdateState() => state.Text = converted.TryGetValue(notice, out var host)
                ? category.IsChecked == true ? $"К импорту · {host}" : $"Категория снята · {host}"
                : "Будет пропущено";
        }
        else if (notice.MapId is { } id)
        {
            var actions = new WrapPanel();
            actions.Children.Add(Button("Перенести без задержки", () =>
            {
                SkippedMaps.Remove(id);
                RefreshCategory(Maps, Profile.Maps.Count(m => !SkippedMaps.Contains(m.Rule.Id)));
                Maps.IsChecked = true;
                UpdateState();
                UpdateSummary();
            }));
            actions.Children.Add(Button("Пропустить", () =>
            {
                SkippedMaps.Add(id);
                RefreshCategory(Maps, Profile.Maps.Count(m => !SkippedMaps.Contains(m.Rule.Id)));
                UpdateState();
                UpdateSummary();
            }));
            row.Children.Add(actions);
            Maps.IsCheckedChanged += (_, _) => UpdateState();
            UpdateState();
            void UpdateState() => state.Text = Maps.IsChecked == true && !SkippedMaps.Contains(id)
                ? "К импорту · без задержки" : "Будет пропущено";
        }
        else
        {
            state.Text = notice.Result == ProxymanProfile.Outcome.ReadError ? "Чтение файла прервано" : "Будет пропущено";
            row.Children.Add(Note(notice.Action));
            row.Children.Add(Button("Перечитать профиль", reload));
        }
        row.Children.Add(new Separator());
        return row;
    }

    private CheckBox Category(string title, int count, bool? enabled = null)
    {
        var check = Choice("", count > 0);
        check.Tag = (title, enabled);
        RefreshCategory(check, count);
        return check;
    }

    private static void RefreshCategory(CheckBox check, int count)
    {
        var (title, enabled) = ((string, bool?))check.Tag!;
        check.Content = $"{title} · {count}" + (enabled == false ? " (выкл. в Proxyman)" : "");
        check.IsEnabled = count > 0;
        if (count == 0) check.IsChecked = false;
    }

    private CheckBox Choice(string title, bool available)
    {
        var check = new CheckBox { Content = title, IsEnabled = available, IsChecked = available };
        categories.Children.Add(check);
        return check;
    }

    private static ScrollViewer Scroll(Control content) => new()
    {
        Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };

    private static TextBlock Heading(string title) => new() { Text = title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
}
