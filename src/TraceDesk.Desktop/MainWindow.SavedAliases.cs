using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private sealed record SavedAlias(AliasKey Key, string Name, string Method, string Path, string Scope);

    private IEnumerable<SavedAlias> SavedAliases()
    {
        foreach (var (key, name) in globalAliases)
        {
            var parts = key.Split(' ', 2);
            if (parts.Length == 2) yield return new(new(true, key), name, parts[0], parts[1], "Все хосты");
        }
        foreach (var (key, name) in aliases)
        {
            var parts = key.Split(' ', 2);
            if (parts.Length == 2 && Uri.TryCreate(parts[1], UriKind.Absolute, out var uri))
                yield return new(new(false, key), name, parts[0], uri.AbsolutePath, uri.GetLeftPart(UriPartial.Authority));
        }
    }

    internal void ShowSavedAliases(object sender, RoutedEventArgs args)
    {
        var table = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single };
        foreach (var (label, property, width) in new[] { ("Алиас", "Name", 2), ("Метод", "Method", 0), ("Путь", "Path", 3), ("Область действия", "Scope", 2) })
            table.Columns.Add(new DataGridTextColumn { Header = label, Binding = new Binding(property),
                Width = width == 0 ? DataGridLength.Auto : new DataGridLength(width, DataGridLengthUnitType.Star) });

        var empty = new TextBlock { Text = "Сохранённых алиасов пока нет", HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var panel = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(3) };
        Ui.Dock(panel, actions, Dock.Top);
        var list = new Grid();
        list.Children.Add(table);
        list.Children.Add(empty);
        panel.Children.Add(list);
        void Refresh(AliasKey? selected)
        {
            var saved = SavedAliases().OrderBy(a => a.Name).ThenBy(a => a.Method).ThenBy(a => a.Path).ThenBy(a => a.Scope).ToList();
            table.ItemsSource = saved;
            table.SelectedItem = saved.FirstOrDefault(a => a.Key == selected);
            empty.Visibility = saved.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void Edit()
        {
            if (table.SelectedItem is SavedAlias item && EditSavedAlias(item) is { } key) Refresh(key);
        }
        void Delete()
        {
            if (table.SelectedItem is not SavedAlias item) return;
            var root = Ui.Shell(this, "Удалить алиас", out var dialog, 470, 190);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Ui.Dock(root, buttons, Dock.Bottom);
            buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true, IsDefault = true });
            buttons.Children.Add(Ui.Button(IconKind.Clear, "Удалить", () => dialog.DialogResult = true));
            root.Children.Add(new TextBlock { Text = $"Удалить алиас «{item.Name}»?\n{item.Method} {item.Path}\n{item.Scope}", TextWrapping = TextWrapping.Wrap });
            if (dialog.ShowDialog() != true) return;
            int index = table.SelectedIndex;
            if (!ChangeAlias(item.Key, item.Key, "")) { Ui.Error(this, Feedback.Text); return; }
            Refresh(null);
            table.SelectedIndex = Math.Min(index, table.Items.Count - 1);
        }
        var edit = Ui.Button(IconKind.Edit, "Редактировать", Edit);
        var delete = Ui.Button(IconKind.Clear, "Удалить", Delete);
        actions.Children.Add(edit);
        actions.Children.Add(delete);
        edit.IsEnabled = delete.IsEnabled = false;
        table.SelectionChanged += (_, _) => edit.IsEnabled = delete.IsEnabled = table.SelectedItem is SavedAlias;
        table.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(table, source) is DataGridRow) Edit();
        };
        panel.IsVisibleChanged += (_, _) => { if (panel.IsVisible) Refresh((table.SelectedItem as SavedAlias)?.Key); };
        OpenWorkspace("Заданные алиасы", panel);
    }

    private AliasKey? EditSavedAlias(SavedAlias item)
    {
        var root = Ui.Shell(this, "Редактировать алиас", out var dialog, 540, 460);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Ui.Dock(root, buttons, Dock.Bottom);
        var fields = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var name = Ui.Text(item.Name);
        var method = Ui.Text(item.Method);
        var path = Ui.Text(item.Path);
        var scope = Ui.Choices(["Все хосты", "Один хост"], item.Key.Global ? "Все хосты" : "Один хост");
        var origin = Ui.Text(item.Key.Global ? "" : item.Scope);
        Ui.Field(fields, "Алиас", name);
        Ui.Field(fields, "HTTP-метод", method);
        Ui.Field(fields, "Путь", path);
        Ui.Field(fields, "Область действия", scope);
        var originField = new StackPanel();
        Ui.Field(originField, "Адрес хоста со схемой", origin);
        fields.Children.Add(originField);
        void ShowOrigin() => originField.Visibility = scope.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        scope.SelectionChanged += (_, _) => ShowOrigin();
        ShowOrigin();
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 5, 3, 0) };
        error.SetResourceReference(TextBlock.ForegroundProperty, "Error");
        fields.Children.Add(error);
        AliasKey? result = null;
        var save = Ui.Primary(Ui.Button("Сохранить", () =>
        {
            var label = name.Text.Trim();
            string verb = method.Text.Trim(), route = path.Text.Trim();
            if (label.Length == 0) { error.Text = "Введите название алиаса."; return; }
            if (verb.Length == 0 || !verb.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c)))
            { error.Text = "Введите HTTP-метод."; return; }
            if (!route.StartsWith('/') || route.IndexOfAny(['?', '#', '\\']) >= 0)
            { error.Text = "Введите путь от / без параметров и фрагмента."; return; }
            bool global = scope.SelectedIndex == 0;
            if (!Uri.TryCreate(global ? "http://example.invalid" : origin.Text.Trim(), UriKind.Absolute, out var host) ||
                host.Scheme is not ("http" or "https" or "ws" or "wss") || host.UserInfo.Length != 0 ||
                host.AbsolutePath != "/" || host.Query.Length != 0 || host.Fragment.Length != 0)
            { error.Text = "Введите адрес хоста, например https://example.org:8443."; return; }
            if (!Uri.TryCreate(host.GetLeftPart(UriPartial.Authority) + route, UriKind.Absolute, out var url))
            { error.Text = "Проверьте путь."; return; }
            var key = new AliasKey(global, verb + " " + (global ? url.AbsolutePath : url.GetLeftPart(UriPartial.Path)));
            if (key != item.Key && (global ? globalAliases : aliases).ContainsKey(key.Value))
            { error.Text = "Для этого метода, пути и области уже задан алиас."; return; }
            if (!ChangeAlias(item.Key, key, label)) { error.Text = Feedback.Text; return; }
            result = key;
            dialog.DialogResult = true;
        }));
        save.IsDefault = true;
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true });
        dialog.ContentRendered += (_, _) => { name.Focus(); name.SelectAll(); };
        dialog.ShowDialog();
        return result;
    }
}
