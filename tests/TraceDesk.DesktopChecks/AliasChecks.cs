using System.Windows.Controls;
using TraceDesk.Core;
using TraceDesk.Desktop;

internal static partial class Program
{
    private static async Task CheckAliasScopes(MainWindow window, Exchange row, string data, IUserProxySettings settings)
    {
        void Save(Exchange entry, bool? allHosts, string value, string expectedScope)
        {
            InModal("Алиас метода", () => window.EditAlias(entry), dialog =>
            {
                var scope = Children<ComboBox>(dialog).Single();
                CheckThat(scope.SelectedItem is string selected && selected.StartsWith(expectedScope), "область алиаса при открытии");
                var path = Children<TextBox>(dialog).Single(box => box.Name == "AliasPath");
                CheckThat(path.IsReadOnly && path.Text == entry.Path && FindButton(dialog, "Копировать путь").IsEnabled,
                    "доступен точный путь для копирования");
                if (allHosts.HasValue) scope.SelectedIndex = allHosts.Value ? 1 : 0;
                Children<TextBox>(dialog).Single(box => box.Name == "AliasName").Text = value;
                Click(FindButton(dialog, "Сохранить"));
            });
        }
        static Exchange Request(string method, string url) => new() { Request = new() { Method = method, Url = url } };
        var other = Request("GET", "https://other.example:9000" + row.Path + "?page=2");
        Save(row, false, "Локальный", "Все хосты");
        var aliasColumn = window.Journal.Columns.Single(c => c.SortMemberPath == "Alias");
        window.Journal.ScrollIntoView(row, aliasColumn);
        window.Journal.UpdateLayout();
        var container = (DataGridRow)window.Journal.ItemContainerGenerator.ContainerFromItem(row);
        var aliasCell = Children<DataGridCell>(container).Single(c => c.Column == aliasColumn);
        CheckThat(Equals(aliasCell.ToolTip, row.Path), "на ячейке алиаса отображается путь");
        var aliasText = (TextBlock)aliasColumn.GetCellContent(row);
        CheckThat(aliasText.Text == "Локальный" && Equals(aliasText.ToolTip, row.Path),
            "при наведении прямо на текст алиаса отображается путь");
        Save(other, null, "Общий", "Все хосты");
        CheckThat(row.Alias == "Локальный" && window.ResolveAlias(other) == "Общий", "локальный алиас имеет приоритет");
        CheckThat(window.ResolveAlias(Request("POST", other.Request.Url)) == "" &&
                  window.ResolveAlias(Request("GET", other.Request.Url.Split('?')[0] + "/extra")) == "", "точное совпадение метода и пути");
        // Exercise saved alias settings against an independent capture history.
        var aliasProfile = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(data, "alias-profile")).FullName;
        System.IO.File.Copy(System.IO.Path.Combine(data,"journal-preferences.json"),System.IO.Path.Combine(aliasProfile,"journal-preferences.json"));
        var restored = new MainWindow(aliasProfile, settings) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        restored.Show();
        try
        {
            CheckThat(restored.ResolveAlias(row) == "Локальный" && restored.ResolveAlias(other) == "Общий", "обе области сохранены");
            restored.ShowSavedAliases(restored, new());
            restored.UpdateLayout();
            var table = Children<DataGrid>(restored.ToolWorkspace).Single();
            CheckThat(table.Items.Count == 2, "список обоих алиасов без записей в журнале");
            string[] Values(object item) => table.Columns.Select(col => ((TextBlock)col.GetCellContent(item)).Text).ToArray();
            var records = table.Items.Cast<object>().Select(Values).ToArray();
            CheckThat(records.Any(values => values.SequenceEqual(new[] { "Общий", "GET", row.Path, "Все хосты" })) &&
                records.Any(values => values.SequenceEqual(new[] { "Локальный", "GET", row.Path, new Uri(row.Request.Url).GetLeftPart(UriPartial.Authority) })),
                "имена, методы, пути и области в списке");
            Button Action(string label) => Children<Button>(restored.ToolWorkspace).Single(b => Equals(b.Content, label));
            var newer = DateTimeOffset.UtcNow;
            Exchange Recorded(string url, DateTimeOffset time) => new() { Started = time, Request = new() { Url = url }, Response = new() { Status = 200 } };
            using var archive = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(CaptureTools.Har([
                Recorded(row.Request.Url, newer), Recorded(other.Request.Url, newer.AddMinutes(-1)), Recorded(other.Request.Url, newer)])));
            restored.ImportJournal(archive);
            var displayed = restored.Journal.Items.Cast<Exchange>().ToArray();
            CheckThat(displayed.Select(x => x.Id).SequenceEqual(new long[] {3,1,2}), "сортировка по времени при импорте, при равном времени — по номеру");
            table.SelectedItem = table.Items.Cast<object>().Single(i => Values(i)[0] == "Общий");
            InModal("Редактировать алиас", () => Click(Action("Редактировать")), dialog =>
            {
                Children<TextBox>(dialog).First().Text = "Обновлённый";
                Click(FindButton(dialog, "Сохранить"));
            });
            CheckThat(restored.ResolveAlias(other) == "Обновлённый" && restored.ResolveAlias(row) == "Локальный", "переименование глобального алиаса из списка");
            table.UpdateLayout();
            table.SelectedItem = table.Items.Cast<object>().Single(i => Values(i)[0] == "Локальный");
            InModal("Удалить алиас", () => Click(Action("Удалить")), dialog => Click(FindButton(dialog,"Отмена")));
            CheckThat(table.Items.Count == 2, "отмена удаления");
            InModal("Удалить алиас", () => Click(Action("Удалить")), dialog => Click(FindButton(dialog,"Удалить")));
            CheckThat(table.Items.Count == 1 && restored.ResolveAlias(row) == "Обновлённый", "удаление локального из списка и наследование общего");
            CheckThat(displayed.All(x => x.Alias == "Обновлённый"), "переименование и удаление обновили ранее записанные строки");
        }
        finally { restored.Close(); await WaitUntil(() => !restored.IsLoaded); }
        var reopened = new MainWindow(aliasProfile, settings) { ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
        reopened.Show();
        try { CheckThat(reopened.ResolveAlias(row) == "Обновлённый" && reopened.ResolveAlias(other) == "Обновлённый", "изменения списка после перезапуска"); }
        finally { reopened.Close(); await WaitUntil(() => !reopened.IsLoaded); }
        Save(row, null, "", "Только этот хост");
        CheckThat(row.Alias == "Общий", "существующая строка наследует общий алиас после удаления локального");
        Save(other, null, "", "Все хосты");
        CheckThat(row.Alias == "" && window.ResolveAlias(other) == "", "удаление общего алиаса обновляет все хосты");
        Console.WriteLine("PASS WPF: области алиаса, приоритет, удаление и сохранение между сеансами.");
    }
}
