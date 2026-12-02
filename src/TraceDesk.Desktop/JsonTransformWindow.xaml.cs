using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

internal partial class JsonTransformWindow : Window
{
    private sealed record Choice(string Label, string Value)
    {
        public override string ToString() => Label;
    }

    private readonly string sourceJson;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim worker = new(1);
    private CancellationTokenSource? fieldsWork;
    private CancellationTokenSource? previewWork;
    private string? completeResult;
    private bool syncing;
    private bool fieldsReady;
    private readonly Dictionary<TreeViewItem, bool> projectionExpansion = [];
    private sealed record FilterInputs(ComboBox Field, ComboBox Operator, TextBox Value);
    private bool pathsLimited;
    internal JsonTextView Preview { get; } = new(multipleValues: true, folding: true);

    internal string? AppliedResult { get; private set; }

    internal JsonTransformWindow(Window owner, string sourceJson, string sourceLabel, bool allowApply = false)
    {
        InitializeComponent();
        Owner = owner;
        MainWindow.SetUpEditorWindow(this,WrapText);
        System.Windows.Automation.AutomationProperties.SetName(Preview, "Предпросмотр результата");
        PreviewHost.Child = Preview;
        var search = Preview.InstallBodySearch(this);
        FindResult.Click += (_, _) => ApplicationCommands.Find.Execute(null, this);
        FoldResult.Click += (_, _) => Preview.SetAllFolded(true);
        UnfoldResult.Click += (_, _) => Preview.SetAllFolded(false);
        this.sourceJson = sourceJson;
        if (allowApply)
        {
            ApplyResult.Visibility = Visibility.Visible;
            ApplyResult.Click += (_, _) =>
            {
                if (completeResult == null) return;
                AppliedResult = completeResult;
                DialogResult = true;
            };
        }
        SourceLabel.Text = sourceLabel;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);

        Comparison.ItemsSource = new Choice[]
        {
            new("Равно  =", "=="), new("Не равно  ≠", "!="), new("Больше  >", ">"), new("Не меньше  ≥", ">="),
            new("Меньше  <", "<"), new("Не больше  ≤", "<="), new("Содержит", "contains"),
            new("Начинается с", "starts_with"), new("Заканчивается на", "ends_with")
        };
        Comparison.SelectedIndex = 0;
        SortOrder.ItemsSource = new[] { "По возрастанию", "По убыванию" };
        SortOrder.SelectedIndex = 0;
        ArraySource.SelectionChanged += async (_, _) => { if (!syncing) await LoadFields(); };
        foreach (var box in new[] { FilterField, Comparison, SortField, SortOrder })
            box.SelectionChanged += (_, _) => Rebuild();
        FilterValue.TextChanged += (_, _) => Rebuild();
        QueryLanguage.ItemsSource=new[]{"JMESPath","jq"};QueryLanguage.SelectedIndex=0;
        QueryLanguage.SelectionChanged+=(_,_)=>{bool jq=QueryLanguage.SelectedIndex==1;JqHelp.Visibility=jq?Visibility.Visible:Visibility.Collapsed;
            Manual.IsChecked=jq || ArraySource.Items.Count==0;Manual.IsEnabled=!jq && ArraySource.Items.Count>0; if(jq)SetExpression(".");else if(ArraySource.Items.Count==0)SetExpression("@"); SwitchMode();};
        JqHelp.Click+=(_,_)=>{var m=new ContextMenu();foreach(var q in MainWindow.JqExamples){var it=new MenuItem{Header=q};it.Click+=(_,_)=>Expression.Text=q;m.Items.Add(it);}m.PlacementTarget=JqHelp;m.IsOpen=true;};
        ClearConditions.Click+=(_,_)=>{AdditionalFilters.Children.Clear();FilterValue.Clear();FilterField.SelectedIndex=0;Rebuild();};
        AddCondition.Click += (_, _) => AddFilter();
        AllFields.Click += (_, _) => SelectAll();
        ProjectionSearch.TextChanged += (_, _) => FilterProjection();
        ClearProjectionSearch.Click += (_, _) => ClearFieldSearch();
        Manual.Click += (_, _) => SwitchMode();
        Expression.TextChanged += (_, _) =>
        {
            if (syncing) return;
            Manual.IsChecked = true;
            BuilderPane.IsEnabled = false;
            Evaluate();
        };
        CopyResult.Click += (_, _) =>
        {
            if (completeResult == null) return;
            try { Clipboard.SetText(completeResult); }
            catch (System.Runtime.InteropServices.ExternalException error) { SetStatus(error.Message, true); }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Evaluate(immediate:true);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && ProjectionSearch.IsKeyboardFocusWithin && ProjectionSearch.Text.Length > 0)
            {
                ClearFieldSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && !search.IsClosed)
            {
                search.Close();
                Preview.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && !ArraySource.IsDropDownOpen && !FilterField.IsDropDownOpen &&
                     !SortField.IsDropDownOpen && !Comparison.IsDropDownOpen && !SortOrder.IsDropDownOpen)
            {
                Close();
                e.Handled = true;
            }
        };
        BuilderPane.IsEnabled = false;
        Expression.IsEnabled = Manual.IsEnabled = CopyResult.IsEnabled = false;
        Loaded += async (_, _) => await LoadSources();
        Closed += (_, _) => lifetime.Cancel();
    }

    private static string? ValueOf(ComboBox box) => (box.SelectedItem as Choice)?.Value;
    private readonly List<CheckBox> FieldBoxes=[];

    private async Task<T> InWorker<T>(Func<T> work, CancellationToken cancellation)
    {
        await worker.WaitAsync(cancellation);
        try
        {
            var result = await Task.Run(work, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return result;
        }
        finally { worker.Release(); }
    }

    private async Task LoadSources()
    {
        SetStatus("Чтение JSON…");
        try
        {
            var paths = await InWorker(() => JsonTransform.ArrayPaths(sourceJson), lifetime.Token);
            Expression.IsEnabled = true;
            Manual.IsEnabled = paths.Count > 0;
            if (paths.Count == 0)
            {
                Manual.IsChecked = true;
                Expression.Text = "@";
                return;
            }
            syncing = true;
            pathsLimited = paths.Count > 256;
            ArraySource.ItemsSource = paths.Take(256).Select(p => new Choice(p == "@" ? "Корневой массив" : p, p)).ToList();
            ArraySource.SelectedItem = ArraySource.Items.Cast<Choice>().FirstOrDefault(c => c.Value == "@")
                ?? ArraySource.Items.Cast<Choice>().FirstOrDefault(c => c.Value is "items" or "\"items\"")
                ?? ArraySource.Items[0];
            syncing = false;
            await LoadFields();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        finally { syncing = false; }
    }

    private async Task LoadFields()
    {
        fieldsWork?.Cancel();
        previewWork?.Cancel();
        if (ValueOf(ArraySource) is not { } path) return;
        using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        fieldsWork = current;
        fieldsReady = false;
        ClearPreview();
        SetStatus("Чтение полей…");
        try
        {
            var fields = await InWorker(() => JsonTransform.Fields(sourceJson, path), current.Token);
            syncing = true;
            var choices = fields.Take(256).Select(f => new Choice(f, f)).ToList();
            FilterField.ItemsSource = new[] { new Choice("Без фильтра", "") }.Concat(choices).ToList();
            SortField.ItemsSource = new[] { new Choice("Исходный порядок", "") }.Concat(choices).ToList();
            FilterField.SelectedIndex = SortField.SelectedIndex = 0;
            Projection.Items.Clear();FieldBoxes.Clear();projectionExpansion.Clear();
            var branches=new Dictionary<string,TreeViewItem>();
            AdditionalFilters.Children.Clear();
            foreach (var choice in choices)
            {
                string field = choice.Value;
                var check = new CheckBox { Content=field, Tag=field, ToolTip=field, IsChecked=true, Margin=new Thickness(4,2,0,2) };
                check.Click += (_, _) =>
                {
                    AllFields.IsChecked = FieldBoxes.All(box => box.IsChecked == true);
                    Rebuild();
                };
                FieldBoxes.Add(check);
                var parent=branches.Keys.Where(p=>field.StartsWith(p+".",StringComparison.Ordinal)).MaxBy(p=>p.Length);
                var node=new TreeViewItem{Header=check};branches[field]=node;
                if(parent==null)Projection.Items.Add(node);else {check.Content=field[(parent.Length+1)..];branches[parent].Items.Add(node);}
            }
            AllFields.IsChecked = true;
            AllFields.IsEnabled = fields.Count != 0;
            bool limited = pathsLimited || fields.Count > 256;
            BuilderLimit.Visibility = limited ? Visibility.Visible : Visibility.Collapsed;
            if (limited) BuilderLimit.Text = "В списках показано до 256 элементов. В ручном выражении доступны все пути и поля.";
            fieldsReady = true;
            FilterProjection();
            syncing = false;
            SwitchMode();
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        finally { if (ReferenceEquals(fieldsWork, current)) fieldsWork = null; }
    }

    private void ClearFieldSearch()
    {
        ProjectionSearch.Clear();
        ProjectionSearch.Focus();
    }

    private void FilterProjection()
    {
        string query = ProjectionSearch.Text.Trim();
        ClearProjectionSearch.Visibility = ProjectionSearch.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (query.Length == 0)
        {
            foreach (var (node, expanded) in projectionExpansion)
            {
                node.Visibility = Visibility.Visible;
                node.IsExpanded = expanded;
            }
            projectionExpansion.Clear();
            Projection.Visibility = Visibility.Visible;
            ProjectionNoMatches.Visibility = Visibility.Collapsed;
            return;
        }

        bool saveExpansion = projectionExpansion.Count == 0;
        bool found = false;
        foreach (TreeViewItem node in Projection.Items) found |= MatchNode(node);
        Projection.Visibility = found ? Visibility.Visible : Visibility.Collapsed;
        ProjectionNoMatches.Visibility = fieldsReady && !found ? Visibility.Visible : Visibility.Collapsed;

        bool MatchNode(TreeViewItem node)
        {
            if (saveExpansion) projectionExpansion[node] = node.IsExpanded;
            bool matchingChild = false;
            foreach (TreeViewItem child in node.Items) matchingChild |= MatchNode(child);
            var path = (string)((CheckBox)node.Header).Tag;
            bool visible = matchingChild || path.Contains(query, StringComparison.OrdinalIgnoreCase);
            node.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            node.IsExpanded = matchingChild;
            return visible;
        }
    }

    private void SelectAll()
    {
        foreach (var check in FieldBoxes) check.IsChecked = AllFields.IsChecked == true;
        Rebuild();
    }

    private void AddFilter()
    {
        var field = new ComboBox { ItemsSource = FilterField.ItemsSource, SelectedIndex = 0 };
        var op = new ComboBox { ItemsSource = Comparison.ItemsSource, SelectedIndex = 0, Margin = new Thickness(0,4,0,0) };
        var value = Ui.Text();
        var inputs = new FilterInputs(field, op, value);
        var row = new StackPanel { Margin = new Thickness(0,7,0,1), Tag = inputs };
        var heading = new DockPanel();
        var remove = Ui.Button(IconKind.Clear, "Удалить", () => { AdditionalFilters.Children.Remove(row); Rebuild(); });
        remove.Padding = new Thickness(6,1,6,1);
        remove.MinHeight = 22;
        Ui.Dock(heading, remove, Dock.Right);
        var conjunction = new TextBlock { Text = "И", VerticalAlignment = VerticalAlignment.Center };
        conjunction.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        heading.Children.Add(conjunction);
        row.Children.Add(heading);
        row.Children.Add(field);
        row.Children.Add(op);
        row.Children.Add(value);
        AdditionalFilters.Children.Add(row);
        System.Windows.Automation.AutomationProperties.SetName(field, "Поле дополнительного условия");
        System.Windows.Automation.AutomationProperties.SetName(op, "Оператор дополнительного условия");
        System.Windows.Automation.AutomationProperties.SetName(value, "Значение дополнительного условия");
        field.SelectionChanged += (_, _) => Rebuild();
        op.SelectionChanged += (_, _) => Rebuild();
        value.TextChanged += (_, _) => Rebuild();
        field.Focus();
        Rebuild();
    }

    private void SwitchMode()
    {
        BuilderPane.IsEnabled = Manual.IsChecked != true;
        if (Manual.IsChecked == true) Evaluate();
        else Rebuild();
    }

    private void Rebuild()
    {
        if (syncing || !fieldsReady || Manual.IsChecked == true) return;
        var sort = ValueOf(SortField);
        SortOrder.IsEnabled = !string.IsNullOrEmpty(sort);
        previewWork?.Cancel();
        try
        {
            var fields = AllFields.IsChecked == true ? null : FieldBoxes.Where(box => box.IsChecked == true)
                .Select(box => (string)box.Tag).ToList();
            if (fields is { Count: 0 }) throw new ArgumentException("Выберите поля результата или отметьте «Все поля».");
            var inputs = new[]{new FilterInputs(FilterField, Comparison, FilterValue)}.Concat(
                AdditionalFilters.Children.Cast<StackPanel>().Select(panel => (FilterInputs)panel.Tag));
            var filters = new List<TransformFilter>();
            foreach (var row in inputs)
            {
                var field = ValueOf(row.Field);
                row.Operator.IsEnabled = row.Value.IsEnabled = !string.IsNullOrEmpty(field);
                if (!string.IsNullOrEmpty(field)) filters.Add(new TransformFilter(field, ValueOf(row.Operator)!, row.Value.Text));
            }
            var generated = JsonTransform.Build(ValueOf(ArraySource)!, filters, sort, SortOrder.SelectedIndex == 1, fields);
            SetExpression(generated);
            Evaluate();
        }
        catch (Exception ex)
        {
            SetExpression("");
            ClearPreview();
            SetStatus(ex.Message, true);
        }
    }

    private void SetExpression(string value)
    {
        syncing = true;
        try { Expression.Text = value; }
        finally { syncing = false; }
    }

    private async void Evaluate(bool immediate = false)
    {
        previewWork?.Cancel();
        ClearPreview();
        var query = Expression.Text.Trim();
        if (query.Length == 0) { SetStatus("Введите выражение JMESPath."); return; }

        using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        previewWork = current;
        SetStatus("Обновление результата…");
        try
        {
            if (!immediate) await Task.Delay(250, current.Token);
            var result = QueryLanguage.SelectedIndex==1 ? await JsonQueries.RunAsync(sourceJson,"jq",query,current.Token) : await InWorker(() => JsonTransform.Evaluate(sourceJson, query), current.Token);
            current.Token.ThrowIfCancellationRequested();
            const int previewLimit = 120_000;
            completeResult = result;
            Preview.IsPartialPreview = result.Length > previewLimit;
            Preview.Text = Preview.IsPartialPreview ? result[..previewLimit] : result;
            FoldResult.IsEnabled = UnfoldResult.IsEnabled = Preview.Folds!.AllFoldings.Any();
            CopyResult.IsEnabled = true;
            ApplyResult.IsEnabled = result != "Нет совпадений";
            SetStatus(result.Length > previewLimit
                ? $"Поиск доступен в первых {previewLimit:N0} символах предпросмотра. Копирование включает весь результат."
                : $"Символов в результате: {result.Length:N0}");
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        finally { if (ReferenceEquals(previewWork, current)) previewWork = null; }
    }

    private void ClearPreview()
    {
        completeResult = null;
        CopyResult.IsEnabled = false;
        FoldResult.IsEnabled = UnfoldResult.IsEnabled = false;
        ApplyResult.IsEnabled = false;
        Preview.Text = "";
    }

    private void SetStatus(string value, bool error = false)
    {
        Feedback.SetResourceReference(TextBlock.ForegroundProperty, error ? "Error" : "Muted");
        Feedback.Text = value;
    }
}
