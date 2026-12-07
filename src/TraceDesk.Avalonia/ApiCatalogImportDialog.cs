using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ApiCatalogWindow
{
    internal async Task PreviewImport(string filename, ApiCatalogImport incoming)
    {
        var source = incoming.Document;
        var existing = store.Documents.OrderBy(item => item.Api.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var group = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { $"Группа из файла · {source.Api.Name}" }
                .Concat(existing.Select(document => GroupLabel(document.Api)))
                .Append("Новая группа…").ToArray(),
            SelectedIndex = 0
        };
        var name = Input("", "Название новой группы");
        var nameField = Field("Название новой группы", name);
        nameField.IsVisible = false;
        var destination = Note();
        var summary = Note();
        var rows = new ListBox
        {
            MaxHeight = 280,
            SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle,
            ItemTemplate = new FuncDataTemplate<ApiCatalogImportRow>((row, _) => row == null ? null : ImportRow(row))
        };
        AutomationProperties.SetName(rows, "Методы для загрузки");
        var selectAll = Button("Выбрать все", rows.SelectAll);
        var selectNone = Button("Снять выбор", rows.UnselectAll);
        var body = new StackPanel { Spacing = 8, Children =
        {
            Heading(source.Api.Name), Note($"{filename} · {incoming.Format}"),
            Field("Группа назначения", group), nameField, destination,
            Row(selectAll, selectNone), rows, summary
        }};
        if (incoming.Warnings.Length > 0)
        {
            body.Children.Add(Heading("Предупреждения импорта"));
            foreach (string warning in incoming.Warnings) body.Children.Add(Note(warning));
        }

        Button? apply = null;
        bool restoring = false;
        ApiCatalogApi? target = null;
        var plan = store.Preview(incoming);
        group.SelectionChanged += (_, _) => UpdateDestination();
        name.TextChanged += (_, _) => { if (nameField.IsVisible) UpdateDestination(); };
        rows.SelectionChanged += (_, _) => { if (!restoring) UpdateSummary(); };
        UpdateDestination(first: true);
        if (!await Confirm("Предпросмотр импорта API", body, "Применить к каталогу", true, button =>
            { apply = button; UpdateSummary(); })) return;

        var selected = SelectedRows().ToArray();
        if (target == null || selected.Length == 0) return;
        var filtered = plan with
        {
            Import = incoming with { Document = new(target, selected.Select(row => row.Method).ToArray()) },
            Rows = selected
        };
        applyingImport = true;
        try { await Task.Run(() => store.Apply(filtered)); }
        finally { applyingImport = false; }
        CatalogChanged?.Invoke();
        if (!IsVisible) return;
        RefreshTree();
        Message(feedback, $"Импортировано методов: {selected.Length} · {target.Name}", "Live");

        IEnumerable<ApiCatalogImportRow> SelectedRows() => rows.SelectedItems?.OfType<ApiCatalogImportRow>() ?? [];

        void UpdateDestination(bool first = false)
        {
            bool newGroup = group.SelectedIndex == existing.Length + 1;
            nameField.IsVisible = newGroup;
            var groupName = name.Text?.Trim() ?? "";
            target = group.SelectedIndex switch
            {
                0 => source.Api,
                int index when index > 0 && index <= existing.Length => existing[index - 1].Api,
                _ when newGroup && groupName.Length > 0 && !existing.Any(item =>
                    string.Equals(item.Api.Name, groupName, StringComparison.OrdinalIgnoreCase)) => source.Api with { Name = groupName },
                _ => null
            };
            destination.Text = target == null ? groupName.Length == 0 ? "Введите название новой группы." : "Группа с таким названием уже есть."
                : ApiSubtitle(target);
            destination.IsVisible = !string.IsNullOrEmpty(destination.Text);
            var selected = (first ? source.Methods : SelectedRows().Select(row => row.Method)).Select(method => method.Identity).ToHashSet();
            plan = store.Preview(incoming with { Document = source with { Api = target ?? source.Api } });
            if (first || !rows.Items.Cast<ApiCatalogImportRow>().SequenceEqual(plan.Rows))
            {
                restoring = true;
                try
                {
                    rows.ItemsSource = plan.Rows;
                    if (selected.Count == plan.Rows.Length) rows.SelectAll();
                    else
                    {
                        rows.UnselectAll();
                        foreach (var row in plan.Rows)
                            if (selected.Contains(row.Method.Identity)) rows.SelectedItems?.Add(row);
                    }
                }
                finally { restoring = false; }
            }
            UpdateSummary();
        }

        void UpdateSummary()
        {
            var selected = SelectedRows().ToArray();
            int added = selected.Count(row => row.Change == ApiCatalogChange.New);
            int updated = selected.Count(row => row.Change == ApiCatalogChange.Updated);
            summary.Text = $"Выбрано {selected.Length} из {plan.Rows.Length} · Новые: {added} · " +
                $"Обновления: {updated} · Без изменений: {selected.Length - added - updated}";
            if (selected.Length > 0 && plan.MetadataChanged && added == 0)
                summary.Text += "\nОбновятся сведения об API.";
            selectAll.IsEnabled = selected.Length < plan.Rows.Length;
            selectNone.IsEnabled = selected.Length > 0;
            if (apply != null) apply.IsEnabled = target != null && selected.Length > 0 && (plan.MetadataChanged || added + updated > 0);
        }
    }

    private static Control ImportRow(ApiCatalogImportRow row)
    {
        var selected = new CheckBox { IsHitTestVisible = false, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        selected.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(ListBoxItem.IsSelected))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = typeof(ListBoxItem) }
        });
        var text = new StackPanel { Spacing = 2, Children =
        {
            new TextBlock { Text = row.Method.Signature, TextWrapping = TextWrapping.Wrap },
            Note($"{row.Method.Name} · {ChangeLabel(row.Change)}")
        }};
        var host = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 6 };
        Add(host, selected, 0);
        Add(host, text, 0, 1);
        AutomationProperties.SetName(host, $"{row.Method.Signature} · {row.Method.Name} · {ChangeLabel(row.Change)}");
        return host;
    }

    private static string GroupLabel(ApiCatalogApi api)
    {
        string subtitle = ApiSubtitle(api);
        return subtitle.Length == 0 ? api.Name : $"{api.Name} · {subtitle}";
    }

    private static string ChangeLabel(ApiCatalogChange change) => change switch
    {
        ApiCatalogChange.New => "Новый", ApiCatalogChange.Updated => "Обновление", _ => "Без изменений"
    };
}
