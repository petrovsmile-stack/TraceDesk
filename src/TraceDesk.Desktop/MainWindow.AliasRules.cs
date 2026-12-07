using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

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
