using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TraceDesk.Core;
namespace TraceDesk.Desktop;
public partial class MainWindow
{
    private Dictionary<string,string> aliases = new(), endpointColors = new();
    private Dictionary<string, string> globalAliases = new();
    private string[] includedHosts=[], excludedHosts=[];
    private AliasRule[] aliasRules = [];
    private Dictionary<string, Dictionary<string, string>> comparisonArrayKeys = new(StringComparer.Ordinal);
    private sealed record Preferences(Dictionary<string,string> Aliases, Dictionary<string,string> Colors, string[] Pins, string[] Hosts, string Search, FilterGroup[] Groups, string? Method, int Status, string[]? Include, string[]? Exclude, Dictionary<string,string>? GlobalAliases = null, AliasRule[]? AliasRules = null, Dictionary<string,JournalFilterSet>? FilterSets = null,
        bool WrapLines = false, string WrapShortcut = "Alt+Z", string FiltersShortcut = "Ctrl+Shift+F", bool MethodPaused = false, bool StatusPaused = false, bool AutoScroll = false,
        Dictionary<string, string>? SelectedPaths = null, string[]? Applications = null,
        Dictionary<string, Dictionary<string, string>>? ComparisonArrayKeys = null, string CompareShortcut = "D", string DeleteShortcut = "Del",
        string[]? UrlSearchHistory = null, string CommentShortcut = "C",
        string PreviousDifferenceShortcut = "S", string NextDifferenceShortcut = "J",
        string EditReplayShortcut = "R", string EditAliasShortcut = "F2", string[]? ImportedFiles = null);
    private string PreferenceFile => Path.Combine(directory,"journal-preferences.json");
    private void LoadPreferences()
    {
        if(!File.Exists(PreferenceFile)) return;
        try
        {
            var p=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PreferenceFile));
            if(p == null) return;
            wrapLines = p.WrapLines;
            JournalAutoScroll.IsChecked = p.AutoScroll;
            if (ReadShortcut(p.WrapShortcut) is { } wrap && ReadShortcut(p.FiltersShortcut) is { } filters &&
                (wrap.Key, wrap.Modifiers) != (filters.Key, filters.Modifiers))
                (wrapShortcut, filtersShortcut) = (p.WrapShortcut, p.FiltersShortcut);
            if (ReadJournalShortcut(p.CompareShortcut) is { } compare && ReadJournalShortcut(p.DeleteShortcut) is { } delete &&
                DistinctShortcuts(ReadShortcut(wrapShortcut)!, ReadShortcut(filtersShortcut)!, compare, delete))
                (compareShortcut, deleteShortcut) = (p.CompareShortcut, p.DeleteShortcut);
            var globalWrap = ReadShortcut(wrapShortcut)!;
            var globalFilters = ReadShortcut(filtersShortcut)!;
            var usedJournalKeys = new HashSet<(System.Windows.Input.Key, System.Windows.Input.ModifierKeys)>
            {
                (globalWrap.Key, globalWrap.Modifiers), (globalFilters.Key, globalFilters.Modifiers),
                ReadJournalShortcut(compareShortcut)!.Value, ReadJournalShortcut(deleteShortcut)!.Value
            };
            string RestoreJournalKey(string shortcut) => ReadJournalShortcut(shortcut) is { } key &&
                usedJournalKeys.Add(key) ? shortcut : "";
            commentShortcut = RestoreJournalKey(p.CommentShortcut);
            editReplayShortcut = RestoreJournalKey(p.EditReplayShortcut);
            editAliasShortcut = RestoreJournalKey(p.EditAliasShortcut);
            if (ReadJournalShortcut(p.PreviousDifferenceShortcut) is { } previousDifference &&
                ReadJournalShortcut(p.NextDifferenceShortcut) is { } nextDifference &&
                DistinctDifferenceShortcuts(globalWrap, globalFilters, previousDifference, nextDifference))
                (previousDifferenceShortcut, nextDifferenceShortcut) = (p.PreviousDifferenceShortcut, p.NextDifferenceShortcut);
            aliases=p.Aliases ?? new(); endpointColors=p.Colors ?? new();
            globalAliases = p.GlobalAliases ?? new();
            aliasRules = p.AliasRules ?? [];
            comparisonArrayKeys = p.ComparisonArrayKeys ?? new(StringComparer.Ordinal);
            urlSearchHistory = (p.UrlSearchHistory ?? []).Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(UrlHistoryLimit).ToArray();
            pinnedHosts.UnionWith(p.Pins ?? []); selectedHosts.UnionWith(p.Hosts ?? []);
            selectedApplications.UnionWith((p.Applications ?? []).Select(name => new JournalSource(name)));
            selectedApplications.UnionWith((p.ImportedFiles ?? []).Select(name => new JournalSource(name, IsFile: true)));
            if (p.SelectedPaths != null)
                foreach (var (host,path) in p.SelectedPaths)
                    if (pinnedHosts.Contains(host) && selectedHosts.Contains(host) && path?.StartsWith('/') == true)
                    {
                        selectedPaths[host] = path;
                        var pinned = pinnedHosts.First(h => h.Equals(host, StringComparison.OrdinalIgnoreCase));
                        for (int i = 0; i < path.Length; i++) if (path[i] == '/') expandedBranches.Add((pinned, path[..i]));
                    }
            filterGroups=p.Groups ?? [];
            if (p.FilterSets != null) filterSets = new(p.FilterSets, StringComparer.OrdinalIgnoreCase);
            journalMethod=Array.IndexOf(quickMethods, p.Method) > 0 ? p.Method : null;
            journalStatusClass=p.Status is >= 1 and <= 5 ? p.Status : 0;
            methodPaused = journalMethod != null && p.MethodPaused;
            statusPaused = journalStatusClass != 0 && p.StatusPaused;
            includedHosts=p.Include ?? []; excludedHosts=p.Exclude ?? []; SetHostPolicy();
            Search.Text=p.Search ?? ""; UpdateJournalFilterButton();
        }
        catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException){Feedback.Text=ex.Message;}
    }
    private bool SavePreferences(Dictionary<string, JournalFilterSet>? updatedSets = null)
    {
        var tmp=PreferenceFile+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            var p=new Preferences(aliases,endpointColors,[..pinnedHosts],[..selectedHosts],Search.Text,filterGroups,journalMethod,journalStatusClass,includedHosts,excludedHosts,globalAliases,aliasRules,updatedSets ?? filterSets,wrapLines,wrapShortcut,filtersShortcut,methodPaused,statusPaused,JournalAutoScroll.IsChecked == true,selectedPaths,
                [..selectedApplications.Where(source => !source.IsFile).Select(source => source.Name)],comparisonArrayKeys,compareShortcut,deleteShortcut,urlSearchHistory,commentShortcut,previousDifferenceShortcut,nextDifferenceShortcut,editReplayShortcut,editAliasShortcut,
                ImportedFiles: [..selectedApplications.Where(source => source.IsFile).Select(source => source.Name)]);
            File.WriteAllText(tmp,JsonSerializer.Serialize(p)); File.Move(tmp,PreferenceFile,true);
            if (updatedSets != null) filterSets = updatedSets;
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Feedback.Text=ex.Message; return false;}
        finally
        {
            try { File.Delete(tmp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal IReadOnlyDictionary<string, string>? GetComparisonArrayKeys(string scope) => comparisonArrayKeys.GetValueOrDefault(scope);

    internal bool SaveComparisonArrayKeys(string scope, Dictionary<string, string> rules)
    {
        var old = comparisonArrayKeys.GetValueOrDefault(scope);
        if (rules.Count == 0) comparisonArrayKeys.Remove(scope);
        else comparisonArrayKeys[scope] = rules;
        if (SavePreferences()) return true;
        if (old == null) comparisonArrayKeys.Remove(scope);
        else comparisonArrayKeys[scope] = old;
        return false;
    }
    private static string GlobalAliasKey(Exchange entry) => entry.Request.Method + " " + entry.Path;

    internal string ResolveAlias(Exchange entry)
    {
        if (aliases.TryGetValue(entry.EndpointKey, out var local)) return local;
        if (globalAliases.TryGetValue(GlobalAliasKey(entry), out var shared)) return shared;
        foreach (var rule in aliasRules)
            if (rule.Generate(entry) is string name) return name;
        return "";
    }

    internal void EditAlias(Exchange entry)
    {
        var route = GlobalAliasKey(entry);
        var local = aliases.GetValueOrDefault(entry.EndpointKey);
        var shared = globalAliases.GetValueOrDefault(route);
        var root = Ui.Shell(this, "Алиас метода", out var dialog, 490, 310);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Ui.Dock(root, buttons, Dock.Bottom);
        var fields = new StackPanel();
        root.Children.Add(fields);
        var routeBar = new DockPanel();
        fields.Children.Add(routeBar);
        var copyPath = Ui.Button(IconKind.Copy, "Копировать путь", () => Copy(entry.Path));
        Ui.Dock(routeBar, copyPath, Dock.Right);
        Ui.Dock(routeBar, new TextBlock { Text = entry.Request.Method, FontFamily = Ui.Mono,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 6, 0) }, Dock.Left);
        var path = Ui.Text(entry.Path, readOnly: true);
        path.Name = "AliasPath";
        path.FontFamily = Ui.Mono;
        path.ToolTip = entry.Path;
        routeBar.Children.Add(path);
        var hostLabel = "Только этот хост · " + entry.Host;
        const string allHosts = "Все хосты";
        bool editingGlobal = local == null;
        var scope = Ui.Choices([hostLabel, allHosts], editingGlobal ? allHosts : hostLabel);
        Ui.Field(fields, "Применять к", scope);
        var name = Ui.Text((editingGlobal ? shared : local) ?? "");
        name.Name = "AliasName";
        Ui.Field(fields, "Алиас", name);
        fields.Children.Add(new TextBlock { Text = "Алиас отдельного хоста имеет приоритет. Чтобы удалить алиас выбранной области, очистите поле.", TextWrapping = TextWrapping.Wrap, Foreground = Ui.Muted });

        scope.SelectionChanged += (_, _) =>
        {
            if (editingGlobal) shared = name.Text; else local = name.Text;
            editingGlobal = Equals(scope.SelectedItem, allHosts);
            name.Text = (editingGlobal ? shared : local) ?? name.Text;
        };
        var save = Ui.Primary(Ui.Button("Сохранить", () => dialog.DialogResult = true));
        save.IsDefault = true;
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true });
        dialog.ContentRendered += (_, _) => { name.Focus(); name.SelectAll(); };
        if (dialog.ShowDialog() != true) return;

        var key = new AliasKey(editingGlobal, editingGlobal ? route : entry.EndpointKey);
        if (!ChangeAlias(key, key, name.Text.Trim())) Ui.Error(this, Feedback.Text);
    }

    private readonly record struct AliasKey(bool Global, string Value)
    {
        public bool Matches(Exchange row) => Value == (Global ? GlobalAliasKey(row) : row.EndpointKey);
    }

    private bool ChangeAlias(AliasKey before, AliasKey after, string name)
    {
        var oldLocal = aliases;
        var oldGlobal = globalAliases;
        aliases = new(oldLocal, oldLocal.Comparer);
        globalAliases = new(oldGlobal, oldGlobal.Comparer);
        (before.Global ? globalAliases : aliases).Remove(before.Value);
        if (name.Length > 0) (after.Global ? globalAliases : aliases)[after.Value] = name;
        if (!SavePreferences())
        {
            (aliases, globalAliases) = (oldLocal, oldGlobal);
            return false;
        }
        foreach (var row in entries.Where(row => before.Matches(row) || after.Matches(row)))
            row.Alias = ResolveAlias(row);
        Journal.Items.Refresh();
        UpdateJournalView();
        return true;
    }
}
