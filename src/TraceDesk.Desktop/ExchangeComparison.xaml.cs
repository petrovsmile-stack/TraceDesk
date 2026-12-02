using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public sealed class SameExchangeConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length == 2 && values[0] is Exchange && ReferenceEquals(values[0], values[1]);
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class ExchangeComparison : UserControl
{
    public static readonly DependencyProperty LeftProperty = DependencyProperty.Register(nameof(Left), typeof(Exchange), typeof(ExchangeComparison));
    public static readonly DependencyProperty RightProperty = DependencyProperty.Register(nameof(Right), typeof(Exchange), typeof(ExchangeComparison));
    public Exchange? Left => (Exchange?)GetValue(LeftProperty);
    public Exchange? Right => (Exchange?)GetValue(RightProperty);
    private IReadOnlyList<ComparedLine> rows = [];
    private CancellationTokenSource? pending;
    private readonly List<object> retainedDetails = [];
    private readonly MainWindow owner;
    private ComparisonArrays? arrayKeySource;
    private bool? showCandidates;
    private GridLength candidateHeight = new(110);

    private ComparisonMode Mode => ChangesOnly.IsChecked == true ? ComparisonMode.Differences :
        WithContext.IsChecked == true ? ComparisonMode.Context : ComparisonMode.FullText;

    internal ExchangeComparison(MainWindow owner)
    {
        this.owner = owner;
        InitializeComponent();
        var options = owner.ComparisonOptions;
        Side.SelectedIndex = options.Side;
        Section.SelectedIndex = options.Section;
        (options.Mode switch
        {
            ComparisonMode.Differences => ChangesOnly,
            ComparisonMode.FullText => FullText,
            _ => WithContext
        }).IsChecked = true;
        FormatJson.IsChecked = options.FormatJson;
        IgnoreJsonOrder.IsChecked = options.IgnoreJsonOrder ?? false;
        InitializeNavigation();
        Loaded += (_, _) =>
        {
            Refresh();
            if (Left is not null) Candidates.ScrollIntoView(Left);
        };
        Unloaded += (_, _) => pending?.Cancel();
    }

    internal void AddEntry(Exchange entry, bool selectRight = false)
    {
        if (Candidates.Items.Contains(entry))
        {
            if (!selectRight || entry == Left || entry == Right) return;
        }
        else
        {
            try { if (entry.RetainDetails() is {} details) retainedDetails.Add(details); }
            catch (System.IO.IOException ex)
            {
                Summary.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                Summary.Text = ex.Message;
                return;
            }
            Candidates.Items.Add(entry);
        }
        if (Left == null) SetValue(LeftProperty, entry);
        else if (entry != Left && (Right == null || selectRight)) SetValue(RightProperty, entry);
        UpdateCandidateList();
        if (IsLoaded) Refresh();
    }

    private void ToggleCandidates(object sender, RoutedEventArgs e)
    {
        showCandidates = Candidates.Visibility != Visibility.Visible;
        UpdateCandidateList();
        if (showCandidates == true && Left != null) Candidates.ScrollIntoView(Left);
    }

    private void UpdateCandidateList()
    {
        bool show = showCandidates ?? Candidates.Items.Count is 1 or > 2;
        if (Candidates.Visibility == Visibility.Visible) candidateHeight = CandidateRow.Height;
        Candidates.Visibility = CandidateSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        CandidateRow.MinHeight = show ? 75 : 0;
        CandidateRow.Height = show ? candidateHeight : new GridLength(0);
        ChooseRequests.Content = show ? "Скрыть список" : "Выбрать запросы";
        ChooseRequests.IsEnabled = Candidates.Items.Count > 0;
    }

    private void ChooseLeft(object sender, RoutedEventArgs e) => Choose(((FrameworkElement)sender).DataContext as Exchange, true);
    private void ChooseRight(object sender, RoutedEventArgs e) => Choose(((FrameworkElement)sender).DataContext as Exchange, false);
    private void Choose(Exchange? row, bool left)
    {
        if (row == null) return;
        if (row == (left ? Right : Left)) SetValue(left ? RightProperty : LeftProperty, left ? Left : Right);
        SetValue(left ? LeftProperty : RightProperty, row);
        Refresh();
    }

    private void RememberOptions(bool includeOrder = false) => owner.ComparisonOptions = new(
        Side.SelectedIndex, Section.SelectedIndex, Mode, FormatJson.IsChecked == true,
        includeOrder ? IgnoreJsonOrder.IsChecked == true : owner.ComparisonOptions.IgnoreJsonOrder);

    private void OptionsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        RememberOptions();
        Refresh();
    }

    private void FormatChanged(object sender, RoutedEventArgs e)
    {
        RememberOptions(includeOrder: sender == IgnoreJsonOrder);
        Refresh();
    }

    private void ViewModeChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        RememberOptions();
        DisplayRows();
        ScheduleSearch();
    }

    private void OpenJsonOptions(object sender, RoutedEventArgs e)
    {
        var menu = JsonOptions.ContextMenu;
        menu.PlacementTarget = JsonOptions;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private (string Scope, string Path) ArrayKeyScope()
    {
        bool response = Side.SelectedIndex == 1;
        string prefix = response ? "response " : "request ";
        string leftPath = Left?.Path ?? "";
        string rightPath = Right?.Path ?? "";
        string path = leftPath;
        if (path.Length == 0 || (owner.GetComparisonArrayKeys(prefix + path) == null &&
                                owner.GetComparisonArrayKeys(prefix + rightPath) != null))
            path = rightPath;
        return (prefix + path, path);
    }

    private void EditArrayKeys(object sender, RoutedEventArgs e)
    {
        var (scope, path) = ArrayKeyScope();
        if (path.Length == 0 || arrayKeySource == null) return;
        var label = Side.SelectedIndex == 1 ? "Тело ответа" : "Тело запроса";
        var dialog = new ArrayKeyEditor(owner, $"{label} · {path}", arrayKeySource.Left, arrayKeySource.Right,
            arrayKeySource.Locations, owner.GetComparisonArrayKeys(scope), rules =>
        {
            if (!owner.SaveComparisonArrayKeys(scope, rules)) return false;
            if (rules.Count > 0)
            {
                IgnoreJsonOrder.IsChecked = true;
                RememberOptions(includeOrder: true);
            }
            return true;
        });
        if (dialog.ShowDialog() == true) Refresh();
    }

    private async void Refresh()
    {
        pending?.Cancel();
        Summary.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        rows = [];
        leftSyntax = [];
        rightSyntax = [];
        contextFolds = [];
        leftFoldPaths = [];
        rightFoldPaths = [];
        expandedFolds.Clear();
        DisplayRows();
        ScheduleSearch();
        var left = Left;
        var right = Right;
        UpdateCandidateList();
        UpdateComparisonHeaders(left, right);
        int section = Section.SelectedIndex;
        JsonOptions.Visibility = FormatJson.Visibility = IgnoreJsonOrder.Visibility =
            section == 2 ? Visibility.Visible : Visibility.Collapsed;
        ArrayKeys.Visibility = Visibility.Collapsed;
        arrayKeySource = null;
        var (scope, path) = ArrayKeyScope();
        var keyRules = owner.GetComparisonArrayKeys(scope);
        ArrayKeys.IsEnabled = path.Length > 0;
        ArrayKeys.Header = keyRules is { Count: > 0 } ? $"Ключи массивов… ({keyRules.Count})" : "Ключи массивов…";
        ArrayKeys.ToolTip = path.Length > 0 ? $"Настроить ключи для {path}" : "Добавьте запрос в сравнение";
        if (section == 2 && owner.ComparisonOptions.IgnoreJsonOrder == null && keyRules is { Count: > 0 })
        {
            IgnoreJsonOrder.IsChecked = true;
            RememberOptions(includeOrder: true);
        }
        JsonOptions.Content = IgnoreJsonOrder.IsChecked == true ? "JSON · без учёта порядка" : "Настройки JSON";
        if (left == null || right == null) { Summary.Text = "В журнале выберите два запроса → ПКМ → «Сравнить запросы»."; return; }
        bool ignoreOrder = section == 2 && IgnoreJsonOrder.IsChecked == true;
        FormatJson.IsEnabled = !(ignoreOrder && keyRules is { Count: > 0 });
        FormatJson.ToolTip = FormatJson.IsEnabled ? null : "Сравнение по ключам использует форматированный JSON";
        using var work = new CancellationTokenSource();
        pending = work;
        Summary.Text = "Сравнение…";
        try
        {
            var options = new ComparisonViewOptions(Side.SelectedIndex, section, Mode, FormatJson.IsChecked == true, ignoreOrder);
            var (result, aStructure, bStructure) = await Task.Run(() =>
            {
                var document = ExchangeDiff.Build(left, right, options, keyRules, work.Token);
                return (document, section == 2 ? ComparisonSyntax.Scan(document.Rows, false, document.Folds, work.Token) : ComparisonSyntax.Empty,
                    section == 2 ? ComparisonSyntax.Scan(document.Rows, true, document.Folds, work.Token) : ComparisonSyntax.Empty);
            }, work.Token);
            work.Token.ThrowIfCancellationRequested();
            rows = result.Rows;
            contextFolds = result.Folds;
            leftSyntax = aStructure.Tokens;
            rightSyntax = bStructure.Tokens;
            leftFoldPaths = aStructure.FoldPaths;
            rightFoldPaths = bStructure.FoldPaths;
            arrayKeySource = result.Arrays;
            ArrayKeys.Visibility = arrayKeySource != null ? Visibility.Visible : Visibility.Collapsed;
            int changed = rows.Count(row => row.Changed);
            if (changed == 0)
            {
                Summary.Text = result.Reordered ? "Совпадает без учёта порядка" : "Совпадает";
                Summary.SetResourceReference(TextBlock.ForegroundProperty, result.Reordered ? "SocketIncoming" : "SocketOutgoing");
            }
            else Summary.Text = $"Строк с различиями: {changed}";
            if (result.Truncated) Summary.Text += " · тело усечено при захвате";
            if (ignoreOrder && !result.IgnoreOrderApplied)
                Summary.Text += " · для сравнения без порядка нужны два полных тела JSON";
            if (result.KeyWarning != null) Summary.Text += " · " + result.KeyWarning;
            DisplayRows();
            ScheduleSearch();
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        finally { if (pending == work) pending = null; }
    }

    private void UpdateComparisonHeaders(Exchange? left, Exchange? right)
    {
        LeftDetails.Text = Details(left, "Слева");
        RightDetails.Text = Details(right, "Справа");
        LeftSearchButton.IsEnabled = left != null;
        RightSearchButton.IsEnabled = right != null;
        string? leftUrl = left?.Request.Url;
        string? rightUrl = right?.Request.Url;
        bool shared = !string.IsNullOrEmpty(leftUrl) && leftUrl == rightUrl;
        SetUrl(SharedUrl, shared ? leftUrl : null);
        SetUrl(LeftUrl, shared ? null : leftUrl);
        SetUrl(RightUrl, shared ? null : rightUrl);

        static string Details(Exchange? entry, string label) => entry == null ? label :
            $"{label} · #{entry.Id} · {entry.Request.Method} · {entry.Response.Status} · {entry.Started:HH:mm:ss.fff} · {JournalMeasureConverter.FormatDuration(entry.DurationMs)}";

        static void SetUrl(TextBlock label, string? url)
        {
            label.Text = url ?? "";
            label.Visibility = string.IsNullOrEmpty(url) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
