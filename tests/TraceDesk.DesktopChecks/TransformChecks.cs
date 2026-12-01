using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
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
