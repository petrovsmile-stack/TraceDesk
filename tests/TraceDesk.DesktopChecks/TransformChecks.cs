using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TraceDesk.Core;
using TraceDesk.Desktop;

internal static class TransformChecks
{
    public static async Task Run(MainWindow window, Exchange response)
    {
        window.Journal.SelectedItem = response;
        window.ResponseTabs.SelectedIndex = 1;
        window.UpdateLayout();
        var open = Descendants<Button>(window.ResponseTabs).Single(b => Equals(b.Content, "Преобразовать JSON"));
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var form = Application.Current.Windows.OfType<JsonTransformWindow>().Single();
        form.Opacity = 0;
        try
        {
            await Until(() => form.CopyResult.IsEnabled, form);
            if (Read(form) is not JsonArray { Count:2 }) throw new Exception("Не выбран массив items.");
            var preview = form.Preview;
            var original = preview.Text;
            var folds = preview.Folds!.AllFoldings.ToList();
            form.FoldResult.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (folds.Count < 3 || folds.Any(f => !f.IsFolded)) throw new Exception("Сворачивание результата JSON");
            form.FindResult.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            form.UpdateLayout();
            var search = Descendants<ICSharpCode.AvalonEdit.Search.SearchPanel>(form).Single(p => !p.IsClosed);
            search.SearchPattern = "error";
            await Until(() => preview.SelectedText == "error", form);
            if (folds.Any(f => f.IsFolded && f.StartOffset < preview.SelectionStart && f.EndOffset > preview.SelectionStart))
                throw new Exception("Совпадение скрыто в свёрнутом блоке");
            search.Close();
            form.UnfoldResult.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (folds.Any(f => f.IsFolded) || preview.Text != original) throw new Exception("Разворачивание результата JSON");
            Pick(form.FilterField, "id");
            Pick(form.Comparison, "Не меньше  ≥");
            form.FilterValue.Text = "1";
            form.AddCondition.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var second = (StackPanel)form.AdditionalFilters.Children[0];
            var boxes = second.Children.OfType<ComboBox>().ToArray();
            Pick(boxes[0], "status");
            Pick(boxes[1], "Не равно  ≠");
            second.Children.OfType<TextBox>().Single().Text = "unknown";
            Pick(form.SortField, "id");
            form.SortOrder.SelectedIndex = 1;
            var status = form.Projection.Items.OfType<TreeViewItem>().Select(n=>(CheckBox)n.Header).Single(c => Equals(c.Tag,"status"));
            status.IsChecked = false;
            status.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await Until(() => form.CopyResult.IsEnabled, form);
            var actual = Read(form);
            var expected = JsonNode.Parse("""[{"id":2},{"id":1}]""");
            if (!JsonNode.DeepEquals(actual,expected) || !form.Expression.Text.Contains("&&"))
                throw new Exception($"Неверный результат двух условий, сортировки и проекции: {actual}");
            form.Expression.Text = "length(items[?status == 'error'])";
            await Until(() => form.CopyResult.IsEnabled, form);
            if (form.Manual.IsChecked != true || Read(form)?.GetValue<int>() != 1)
                throw new Exception("Ручной запрос JMESPath не применён.");
            form.Expression.Text = "[?";
            await Until(() => form.Feedback.Text.Contains("Ошибка JMESPath"), form);
            if (form.Preview.Text.Length != 0 || form.CopyResult.IsEnabled)
                throw new Exception("После ошибки остался прежний результат.");
            form.Manual.IsChecked = false;
            form.Manual.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await Until(() => form.CopyResult.IsEnabled, form);
            if (!JsonNode.DeepEquals(Read(form),expected)) throw new Exception("Параметры конструктора не восстановлены.");
            form.QueryLanguage.SelectedIndex=1;form.Expression.Text=".items | map(.id) | add";
            await Until(()=>form.CopyResult.IsEnabled,form);
            if(Read(form)?.GetValue<int>()!=3)throw new Exception("jq в окне преобразования");
            Console.WriteLine("PASS WPF JSON Transform: body action, nested source, two filters, descending sort, projection, manual query, error and return to builder.");
        }
        finally { form.Close(); }
        await CheckFieldSearchAndScrolling(window);
    }

    private static async Task CheckFieldSearchAndScrolling(MainWindow window)
    {
        var row = new JsonObject
        {
            ["Instrument"] = new JsonObject { ["InstrumentId"] = 1, ["Name"] = "Example" }
        };
        for (int index = 0; index < 85; index++) row["Metric" + index] = index;
        var form = new JsonTransformWindow(window, new JsonArray(row).ToJsonString(), "Тест полей результата") { Opacity = 0 };
        form.Show();
        try
        {
            await Until(() => form.CopyResult.IsEnabled, form);
            var instrument = Field(form.Projection.Items, "Instrument");
            var instrumentId = Field(instrument.Items, "Instrument.InstrumentId");
            var metric = Field(form.Projection.Items, "Metric0");
            var uncheckedField = (CheckBox)metric.Header;
            form.UpdateLayout();
            form.BuilderScroll.ScrollToVerticalOffset(340);
            await Until(() => form.BuilderScroll.VerticalOffset > 0, form);
            double builderOffset = form.BuilderScroll.VerticalOffset;
            Wheel((CheckBox)instrument.Header, -120);
            await Until(() => form.BuilderScroll.VerticalOffset > builderOffset, form);
            double previewOffset = form.Preview.TextArea.TextView.VerticalOffset;
            Wheel(form.Preview.TextArea.TextView, -120);
            await Until(() => form.Preview.TextArea.TextView.VerticalOffset > previewOffset, form);

            uncheckedField.IsChecked = false;
            uncheckedField.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            string expression = form.Expression.Text;
            bool expanded = instrument.IsExpanded;
            form.ProjectionSearch.Text = "instrument.instrumentID";
            if (form.Expression.Text != expression || !instrument.IsExpanded ||
                instrumentId.Visibility != Visibility.Visible || metric.Visibility != Visibility.Collapsed)
                throw new Exception("Поиск по пути должен раскрывать совпадение и сохранять выражение.");

            form.ProjectionSearch.Text = "instrumentid";
            if (instrumentId.Visibility != Visibility.Visible || !instrument.IsExpanded)
                throw new Exception("Поиск по имени вложенного поля.");
            form.ProjectionSearch.Text = "unknown-field";
            if (form.ProjectionNoMatches.Visibility != Visibility.Visible || form.Projection.Visibility != Visibility.Collapsed)
                throw new Exception("Пустой результат поиска по полям.");
            form.ClearProjectionSearch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (form.ProjectionSearch.Text.Length != 0 || metric.Visibility != Visibility.Visible ||
                instrument.IsExpanded != expanded || uncheckedField.IsChecked != false || form.Expression.Text != expression)
                throw new Exception("Очистка поиска должна вернуть дерево без изменения выбранных полей.");
            Console.WriteLine("PASS WPF JSON Transform: mouse-wheel scrolling and field search preserve the projection.");
        }
        finally { form.Close(); }

        static TreeViewItem Field(ItemCollection items, string path) =>
            items.OfType<TreeViewItem>().Single(node => ((CheckBox)node.Header).Tag is string value && value.Replace("\"", "") == path);

        static void Wheel(UIElement source, int delta) => source.RaiseEvent(
            new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = Mouse.MouseWheelEvent });
    }

    private static JsonNode? Read(JsonTransformWindow window) => JsonNode.Parse(window.Preview.Text);
    private static void Pick(ComboBox box, string name) =>
        box.SelectedItem = box.Items.Cast<object>().Single(item => item.ToString() == name);

    private static async Task Until(Func<bool> predicate, JsonTransformWindow window)
    {
        var timer = Stopwatch.StartNew();
        while (!predicate())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException(window.Feedback.Text);
            await Task.Delay(25);
        }
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T:DependencyObject
    {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T t) yield return t;
            foreach (var desc in Descendants<T>(child)) yield return desc;
        }
    }
}
