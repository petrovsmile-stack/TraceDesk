using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed class ComparisonCandidate(Exchange entry) : INotifyPropertyChanged
{
    public Exchange Exchange { get; } = entry;
    public string Time => JournalFormat.FormatTime(Exchange.Started);
    public bool Left { get; private set; }
    public bool Right { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Update(Exchange? left, Exchange? right)
    {
        Left = ReferenceEquals(Exchange, left);
        Right = ReferenceEquals(Exchange, right);
        PropertyChanged?.Invoke(this, new(nameof(Left)));
        PropertyChanged?.Invoke(this, new(nameof(Right)));
    }
}

public sealed partial class ExchangeComparison : UserControl
{
    private static readonly Geometry Expand = Geometry.Parse("M5,9 L12,16 19,9");
    private static readonly Geometry Collapse = Geometry.Parse("M5,16 L12,9 19,16");
    private readonly ObservableCollection<ComparisonCandidate> candidates = [];
    private readonly Dictionary<long, Exchange> candidatesById = [];
    private readonly Dictionary<long, object?> retainedDetails = [];
    private MainWindow? owner;
    private CancellationTokenSource? pending;
    private ExchangeDiff? comparison;
    private ComparisonSyntax leftSyntax = ComparisonSyntax.Empty, rightSyntax = ComparisonSyntax.Empty;
    private GridLength candidateHeight = new(110);
    private bool? showCandidates;
    private string summaryColor = "Muted";
    private IReadOnlyList<ComparedLine> Rows => comparison?.Rows ?? [];
    internal Exchange? Left { get; private set; }
    internal Exchange? Right { get; private set; }
    internal int CandidateCount => candidates.Count;

    private ComparisonMode Mode => ChangesOnly.IsChecked == true ? ComparisonMode.Differences
        : FullText.IsChecked == true ? ComparisonMode.FullText : ComparisonMode.Context;

    public ExchangeComparison()
    {
        InitializeComponent();
        Candidates.ItemsSource = candidates;
        InitializeNavigation();
    }

    internal ExchangeComparison(MainWindow owner) : this()
    {
        var options = owner.ComparisonOptions;
        Side.SelectedIndex = options.Side;
        Section.SelectedIndex = options.Section;
        (options.Mode switch
        {
            ComparisonMode.FullText => FullText,
            ComparisonMode.Differences => ChangesOnly,
            _ => WithContext
        }).IsChecked = true;
        FormatJson.IsChecked = options.FormatJson;
        IgnoreJsonOrder.IsChecked = options.IgnoreJsonOrder ?? false;
        this.owner = owner;
        UpdatePalette();
        Refresh();
    }

    internal void AddEntries(IEnumerable<Exchange> entries, bool selectRight = false)
    {
        foreach (var entry in entries)
        {
            if (!candidatesById.TryGetValue(entry.Id, out var stored))
            {
                candidatesById.Add(entry.Id, stored = entry);
                candidates.Add(new(entry));
            }
            if (Left == null) Left = stored;
            else if (stored != Left && (Right == null || selectRight)) Right = stored;
        }
        CandidateChanged();
    }

    internal void Stop()
    {
        pending?.Cancel();
        StopSearch();
        retainedDetails.Clear();
    }

    internal void UpdatePalette(bool refreshCandidates = false)
    {
        if (refreshCandidates)
        {
            var selection = Candidates.SelectedItem;
            Candidates.ItemsSource = null;
            Candidates.ItemsSource = candidates;
            if (selection != null) Candidates.SelectedItem = selection;
        }
        LeftEditor.UpdatePalette();
        RightEditor.UpdatePalette();
        Overview.InvalidateVisual();
        Summary.Foreground = DiffText.BrushFor(summaryColor);
    }

    private void ToggleCandidates(object? sender, RoutedEventArgs e)
    {
        showCandidates = !Candidates.IsVisible;
        UpdateCandidateList();
        if (showCandidates == true && Left != null)
            Candidates.ScrollIntoView(candidates.First(item => item.Exchange == Left), null);
    }

    private void UpdateCandidateList()
    {
        bool show = showCandidates ?? candidates.Count is 1 or > 2;
        var row = ((Grid)Candidates.Parent!).RowDefinitions[0];
        if (Candidates.IsVisible) candidateHeight = row.Height;
        Candidates.IsVisible = CandidateSplitter.IsVisible = show;
        row.MinHeight = show ? 75 : 0;
        row.Height = show ? candidateHeight : new GridLength(0);
        ChooseCaption.Text = show ? "Скрыть список" : "Выбрать запросы";
        ChooseIcon.Data = show ? Collapse : Expand;
        ChooseRequests.IsEnabled = candidates.Count != 0;
    }

    private void ChooseLeft(object? sender, RoutedEventArgs e) => Choose((sender as Control)?.DataContext as ComparisonCandidate, true);
    private void ChooseRight(object? sender, RoutedEventArgs e) => Choose((sender as Control)?.DataContext as ComparisonCandidate, false);

    private void Choose(ComparisonCandidate? candidate, bool left)
    {
        if (candidate == null) return;
        var entry = candidate.Exchange;
        if (left)
        {
            if (entry == Right) Right = Left;
            Left = entry;
        }
        else
        {
            if (entry == Left) Left = Right;
            Right = entry;
        }
        CandidateChanged();
    }

    private void CandidateChanged()
    {
        foreach (var candidate in candidates) candidate.Update(Left, Right);
        UpdateCandidateList();
        Refresh();
    }

    private void RememberOptions(bool includeOrder = false)
    {
        if (owner == null) return;
        owner.ComparisonOptions = new(Side.SelectedIndex, Section.SelectedIndex, Mode, FormatJson.IsChecked == true,
            includeOrder ? IgnoreJsonOrder.IsChecked == true : owner.ComparisonOptions.IgnoreJsonOrder);
    }

    private void OptionsChanged(object? sender, SelectionChangedEventArgs e)
    {
        RememberOptions();
        Refresh();
    }

    private void FormatChanged(object? sender, RoutedEventArgs e)
    {
        RememberOptions(sender == IgnoreJsonOrder);
        Refresh();
    }

    private void ViewModeChanged(object? sender, RoutedEventArgs e)
    {
        RememberOptions();
        DisplayRows();
        ScheduleSearch();
    }

    private (string Scope, string Path) ArrayKeyScope()
    {
        string prefix = Side.SelectedIndex == 1 ? "response " : "request ";
        string path = Left?.Path ?? "";
        string other = Right?.Path ?? "";
        if (path.Length == 0 || (owner?.GetComparisonArrayKeys(prefix + path) == null &&
                                 owner?.GetComparisonArrayKeys(prefix + other) != null))
            path = other;
        return (prefix + path, path);
    }

    private async void EditArrayKeys(object? sender, RoutedEventArgs e)
    {
        var (scope, path) = ArrayKeyScope();
        if (owner == null || path.Length == 0 || comparison?.Arrays is not { } arrays) return;
        string label = Side.SelectedIndex == 1 ? "Тело ответа" : "Тело запроса";
        var dialog = new ArrayKeyEditor($"{label} · {path}", arrays, owner.GetComparisonArrayKeys(scope),
            rules => owner.SaveComparisonArrayKeys(scope, rules));
        if (!await dialog.ShowDialog<bool>(owner)) return;
        if (owner.GetComparisonArrayKeys(scope) is { Count: > 0 })
        {
            IgnoreJsonOrder.IsChecked = true;
            RememberOptions(includeOrder: true);
        }
        Refresh();
    }

    private async void Refresh()
    {
        if (owner == null) return;
        pending?.Cancel();
        comparison = null;
        leftSyntax = rightSyntax = ComparisonSyntax.Empty;
        expandedFolds.Clear();
        DisplayRows();
        ScheduleSearch();

        UpdateHeaders();
        bool body = Section.SelectedIndex == 2;
        JsonOptions.IsVisible = body;
        ArrayKeys.IsVisible = false;
        var (scope, path) = ArrayKeyScope();
        var keys = owner.GetComparisonArrayKeys(scope);
        ArrayKeys.IsEnabled = path.Length != 0;
        ArrayKeys.Header = keys is { Count: > 0 } ? $"Ключи массивов… ({keys.Count})" : "Ключи массивов…";
        ToolTip.SetTip(ArrayKeys, path.Length > 0 ? $"Настроить ключи для {path}" : null);
        if (body && owner.ComparisonOptions.IgnoreJsonOrder == null && keys is { Count: > 0 })
        {
            IgnoreJsonOrder.IsChecked = true;
            RememberOptions(includeOrder: true);
        }
        bool order = body && IgnoreJsonOrder.IsChecked == true;
        JsonOptionsCaption.Text = order ? "JSON · без учёта порядка" : "Настройки JSON";
        FormatJson.IsEnabled = !(order && keys is { Count: > 0 });
        ToolTip.SetTip(FormatJson, FormatJson.IsEnabled ? null : "Сравнение по ключам использует форматированный JSON");
        if (Left is not { } left || Right is not { } right)
        {
            SetSummary("Выберите в журнале хотя бы два запроса и нажмите «Сравнить выбранные» в контекстном меню.");
            return;
        }
        foreach (long id in retainedDetails.Keys.Where(id => id != left.Id && id != right.Id).ToArray())
            retainedDetails.Remove(id);
        var leftLease = retainedDetails.GetValueOrDefault(left.Id);
        var rightLease = retainedDetails.GetValueOrDefault(right.Id);
        using var work = new CancellationTokenSource();
        pending = work;
        var token = work.Token;
        var options = owner.ComparisonOptions with { IgnoreJsonOrder = order };
        SetSummary("Сравнение…");
        try
        {
            var (result, a, b, leases) = await Task.Run(() =>
            {
                var leases = (Left: leftLease ?? left.RetainDetails(), Right: rightLease ?? right.RetainDetails());
                token.ThrowIfCancellationRequested();
                var result = ExchangeDiff.Build(left, right, options, keys, token);
                return (result, body ? ComparisonSyntax.Scan(result.Rows, false, result.Folds, token) : ComparisonSyntax.Empty,
                    body ? ComparisonSyntax.Scan(result.Rows, true, result.Folds, token) : ComparisonSyntax.Empty, leases);
            }, token);
            token.ThrowIfCancellationRequested();
            retainedDetails[left.Id] = leases.Left;
            retainedDetails[right.Id] = leases.Right;
            comparison = result;
            leftSyntax = a;
            rightSyntax = b;
            ArrayKeys.IsVisible = result.Arrays != null;
            int changed = result.Rows.Count(row => row.Changed);
            string status = changed != 0 ? ""
                : result.Reordered ? "Совпадает без учёта порядка" : "Совпадает";
            if (result.Truncated) status += " · тело усечено при захвате";
            if (order && !result.IgnoreOrderApplied) status += " · для сравнения без порядка нужны два полных тела JSON";
            if (result.KeyWarning != null) status += " · " + result.KeyWarning;
            SetSummary(status, changed != 0 ? "Muted" : result.Reordered ? "SocketIncoming" : "SocketOutgoing");
            DisplayRows();
            ScheduleSearch();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (JournalEntryExpiredException) when (!token.IsCancellationRequested)
        {
            SetSummary("Данные выбранного запроса уже удалены из журнала. Выберите другой запрос.", "Error");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            if (!token.IsCancellationRequested) SetSummary(ex.Message, "Error");
        }
        finally { if (pending == work) pending = null; }
    }

    private void SetSummary(string value, string brush = "Muted")
    {
        summaryColor = brush;
        Summary.Foreground = DiffText.BrushFor(brush);
        Summary.Text = value.TrimStart(' ', '·');
        Summary.IsVisible = Summary.Text.Length > 0;
    }

    private void UpdateHeaders()
    {
        LeftDetails.Text = Details(Left, "Слева");
        RightDetails.Text = Details(Right, "Справа");
        LeftSearchButton.IsEnabled = Left != null;
        RightSearchButton.IsEnabled = Right != null;
        string? left = Left?.Request.Url, right = Right?.Request.Url;
        bool shared = !string.IsNullOrEmpty(left) && left == right;
        SetUrl(SharedUrl, shared ? left : null);
        SetUrl(LeftUrl, shared ? null : left);
        SetUrl(RightUrl, shared ? null : right);

        static string Details(Exchange? entry, string label) => entry == null ? label :
            $"{label} · #{entry.Id} · {entry.Request.Method} · {entry.Response.Status} · {JournalFormat.FormatTime(entry.Started)} · {JournalFormat.FormatDuration(entry.DurationMs)}";
        static void SetUrl(UrlPreview label, string? url)
        {
            label.Text = url;
            label.IsVisible = !string.IsNullOrEmpty(url);
        }
    }
}
