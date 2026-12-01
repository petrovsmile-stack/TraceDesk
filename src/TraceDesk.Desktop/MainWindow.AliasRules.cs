using System.Collections.ObjectModel;
using System.IO.Enumeration;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

internal sealed class AliasRule
{
    public bool Enabled { get; set; } = true;
    public string Host { get; set; } = "*";
    public string Method { get; set; } = "*";
    public string Path { get; set; } = "/*";
    public string Template { get; set; } = "{method} {last}";
    public AliasRule Copy() => (AliasRule)MemberwiseClone();

    public string? Generate(Exchange entry)
    {
        if (!Enabled || !FileSystemName.MatchesSimpleExpression(Host, entry.Host, true) ||
            !FileSystemName.MatchesSimpleExpression(Method, entry.Request.Method, true) ||
            !FileSystemName.MatchesSimpleExpression(Path, entry.Path, false)) return null;
        var segments = entry.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return Regex.Replace(Template, @"\{(host|method|path|last(?:-[123])?)\}", match => match.Groups[1].Value switch
        {
            "host" => entry.Host, "method" => entry.Request.Method, "path" => entry.Path,
            "last-1" => segments.Length >= 2 ? segments[^2] : "",
            "last-2" => segments.Length >= 3 ? segments[^3] : "",
            "last-3" => segments.Length >= 4 ? segments[^4] : "",
            _ => segments.Length > 0 ? segments[^1] : "/"
        });
    }
}

public partial class MainWindow
{
    internal void EditAliasRules(object sender, RoutedEventArgs args)
    {
        var root = Ui.Shell(this, "Правила алиасов", out var dialog, 760, 420);
        var draft = new ObservableCollection<AliasRule>(aliasRules.Select(rule => rule.Copy()));
        Ui.Dock(root, new TextBlock { Text = "Первое подходящее правило задаёт алиас. В маске * означает любое число символов, ? — один символ. В имени доступны {method}, {host}, {path}, {last} (последний сегмент пути) и три предыдущих: {last-1}, {last-2}, {last-3}. Отсутствующий сегмент даёт пустую строку.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) }, Dock.Top);
        var bar = new WrapPanel();
        Ui.Dock(root, bar, Dock.Bottom);
        var table = new DataGrid { ItemsSource = draft, AutoGenerateColumns = false, IsReadOnly = false,
            CanUserAddRows = false, CanUserDeleteRows = false, CanUserSortColumns = false, SelectionMode = DataGridSelectionMode.Single };
        table.Columns.Add(new DataGridCheckBoxColumn { Header = "Вкл.", Binding = new Binding(nameof(AliasRule.Enabled)) });
        foreach (var (label, field) in new[] { ("Хост", "Host"), ("Метод", "Method"), ("Путь", "Path"), ("Шаблон имени", "Template") })
            table.Columns.Add(new DataGridTextColumn { Header = label, Binding = new Binding(field), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        root.Children.Add(table);
        void Commit() { table.CommitEdit(DataGridEditingUnit.Cell, true); table.CommitEdit(DataGridEditingUnit.Row, true); }
        void Move(int step)
        {
            Commit();
            int from = table.SelectedIndex, to = from + step;
            if (from >= 0 && to >= 0 && to < draft.Count) { draft.Move(from, to); table.SelectedIndex = to; }
        }
        bar.Children.Add(Ui.Button("Добавить", () => { Commit(); var rule = new AliasRule(); draft.Add(rule); table.SelectedItem = rule; table.ScrollIntoView(rule); }));
        bar.Children.Add(Ui.Button("Удалить", () => { Commit(); if (table.SelectedIndex >= 0) draft.RemoveAt(table.SelectedIndex); }));
        bar.Children.Add(Ui.Button("Выше", () => Move(-1)));
        bar.Children.Add(Ui.Button("Ниже", () => Move(1)));
        bar.Children.Add(new Button { Content = "Отмена", IsCancel = true });
        bar.Children.Add(Ui.Primary(Ui.Button("Сохранить", () =>
        {
            Commit();
            foreach (var rule in draft)
            {
                if (new[] { rule.Host, rule.Method, rule.Path, rule.Template }.Any(string.IsNullOrWhiteSpace))
                {
                    table.SelectedItem = rule;
                    Ui.Error(dialog, "Заполните хост, метод, путь и шаблон имени. Для любого значения укажите *.");
                    return;
                }
            }
            dialog.DialogResult = true;
        })));
        if (dialog.ShowDialog() != true) return;
        aliasRules = draft.ToArray();
        foreach (var row in entries) row.Alias = ResolveAlias(row);
        SavePreferences();
        Journal.Items.Refresh();
        UpdateJournalView();
    }
}
