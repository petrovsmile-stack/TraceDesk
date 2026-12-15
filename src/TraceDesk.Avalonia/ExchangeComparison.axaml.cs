using System.Collections.Frozen;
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
    public string Comment => Exchange.Comment;
    public string CommentLabel => Comment.Length > 0 ? Comment : "Добавить…";
    public bool Left { get; private set; }
    public bool Right { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void UpdateComment()
    {
        PropertyChanged?.Invoke(this, new(nameof(Comment)));
        PropertyChanged?.Invoke(this, new(nameof(CommentLabel)));
    }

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
    private enum SummaryKind { Message, Match, Reordered, Error }

    private static readonly Geometry Expand = Geometry.Parse("M5,9 L12,16 19,9");
    private static readonly Geometry Collapse = Geometry.Parse("M5,16 L12,9 19,16");
    private readonly ObservableCollection<ComparisonCandidate> candidates = [];
    private readonly Dictionary<long, ComparisonCandidate> candidatesById = [];
    private readonly Dictionary<long, object?> retainedDetails = [];
    private MainWindow? owner;
    private CancellationTokenSource? pending;
    private ExchangeDiff? comparison;
    private ComparisonSyntax leftSyntax = ComparisonSyntax.Empty, rightSyntax = ComparisonSyntax.Empty;
    private IReadOnlyDictionary<ComparedLine, InlineComparison.Change[]> inlineChanges =
        FrozenDictionary<ComparedLine, InlineComparison.Change[]>.Empty;
    private GridLength candidateHeight;
    private bool? showCandidates;
    private IReadOnlyList<ComparedLine> Rows => comparison?.Rows ?? [];
    internal Exchange? Left { get; private set; }
    internal Exchange? Right { get; private set; }
    internal int CandidateCount => candidates.Count;

    private ComparisonMode Mode => ChangesOnly.IsChecked == true ? ComparisonMode.Differences
        : FullText.IsChecked == true ? ComparisonMode.FullText : ComparisonMode.Context;
    private bool InlineView => InlineLayout.IsChecked == true;
    private DiffText VisibleEditor => InlineView ? InlineEditor : LeftEditor;

    public ExchangeComparison()
    {
        InitializeComponent();
        // Leave room for three candidates, the header, row dividers and horizontal scrollbar.
        double rowHeight = (double)Application.Current!.Resources["JournalRowHeight"]!;
        candidateHeight = new GridLength(4 * rowHeight + 14);
        _ = new ComparisonRowLayout(LeftEditor, RightEditor);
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
        (options.Inline ? InlineLayout : SideBySide).IsChecked = true;
        IgnoreWhitespace.IsChecked = options.IgnoreWhitespace;
        (options.SoftHighlight ? SoftHighlight : UnderlinedHighlight).IsChecked = true;
        InspectJsonFields.IsChecked = options.InspectJsonFields;
        ShowLayout();
        this.owner = owner;
        UpdatePalette();
        ApplyComparisonAppearance();
        Refresh();
    }

    internal void AddEntries(IEnumerable<Exchange> entries, bool selectRight = false)
    {
        foreach (var entry in entries)
        {
            if (!candidatesById.TryGetValue(entry.Id, out var candidate))
            {
                candidate = new(entry);
                candidatesById.Add(entry.Id, candidate);
                candidates.Add(candidate);
            }
            var stored = candidate.Exchange;
            if (Left == null) Left = stored;
            else if (stored != Left && (Right == null || selectRight)) Right = stored;
        }
        CandidateChanged();
    }

    internal void Stop()
    {
        pending?.Cancel();
        StopSearch();
        ResetFieldInspector();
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
        InlineEditor.UpdatePalette();
        Overview.InvalidateVisual();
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

    private void ChooseLeft(object? sender, RoutedEventArgs e) => Choose(sender as CheckBox, left: true);
    private void ChooseRight(object? sender, RoutedEventArgs e) => Choose(sender as CheckBox, left: false);

    private async void EditComparisonComment(object? sender, RoutedEventArgs e)
    {
        if (owner != null && sender is Button { DataContext: ComparisonCandidate candidate })
            await owner.EditEntryComment(candidate.Exchange);
    }

    internal void RefreshComment(Exchange row)
    {
        if (!candidatesById.TryGetValue(row.Id, out var candidate)) return;
        candidate.UpdateComment();
        UpdateComments();
    }

    private void Choose(CheckBox? selector, bool left)
    {
        if (selector?.DataContext is not ComparisonCandidate candidate) return;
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
        selector.SetCurrentValue(CheckBox.IsCheckedProperty, true);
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
            includeOrder ? IgnoreJsonOrder.IsChecked == true : owner.ComparisonOptions.IgnoreJsonOrder,
            InlineView, IgnoreWhitespace.IsChecked == true, SoftHighlight.IsChecked == true, InspectJsonFields.IsChecked == true);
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

    private void AppearanceChanged(object? sender, RoutedEventArgs e)
    {
        if (sender == SoftHighlight || sender == UnderlinedHighlight)
        {
            SoftHighlight.IsChecked = sender == SoftHighlight;
            UnderlinedHighlight.IsChecked = sender == UnderlinedHighlight;
        }
        RememberOptions();
        owner?.SaveComparisonAppearance();
        ApplyComparisonAppearance();
    }

    private void ApplyComparisonAppearance()
    {
        bool soft = SoftHighlight.IsChecked == true;
        bool fields = Section.SelectedIndex == 2 && InspectJsonFields.IsChecked == true;
        LeftEditor.SetAppearance(soft, fields);
        RightEditor.SetAppearance(soft, fields);
        InlineEditor.SetAppearance(soft, fields);
        if (!fields) ResetFieldInspector();
    }

    private void ViewModeChanged(object? sender, RoutedEventArgs e)
    {
        RememberOptions();
        DisplayRows();
        ScheduleSearch();
    }

    private void LayoutChanged(object? sender, RoutedEventArgs e)
    {
        RememberOptions();
        ShowLayout();
        DisplayRows();
        ScheduleSearch();
        if (Overview.Active >= 0) RevealLine(Overview.Active, Rows[Overview.Active].LeftText == null);
    }

    private void ShowLayout()
    {
        InlinePane.IsVisible = InlineEditor.IsVisible = InlineView;
        LeftPane.IsVisible = RightPane.IsVisible = HeaderDivider.IsVisible =
            LeftEditor.IsVisible = RightEditor.IsVisible = EditorDivider.IsVisible = !InlineView;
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
        if (!await WindowChrome.ShowDialog<bool>(dialog, owner, "JsonBraces")) return;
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
        ResetFieldInspector();
        comparison = null;
        leftSyntax = rightSyntax = ComparisonSyntax.Empty;
        inlineChanges = FrozenDictionary<ComparedLine, InlineComparison.Change[]>.Empty;
        expandedFolds.Clear();
        DisplayRows();
        ScheduleSearch();

        UpdateHeaders();
        bool body = Section.SelectedIndex == 2;
        JsonOptions.IsVisible = body;
        ApplyComparisonAppearance();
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
        UpdateSettingsCaption(order);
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
            var (result, a, b, changes, leases) = await Task.Run(() =>
            {
                var leases = (Left: leftLease ?? left.RetainDetails(), Right: rightLease ?? right.RetainDetails());
                token.ThrowIfCancellationRequested();
                var result = ExchangeDiff.Build(left, right, options, keys, token);
                return (result, body ? ComparisonSyntax.Scan(result.Rows, false, result.Folds, token) : ComparisonSyntax.Empty,
                    body ? ComparisonSyntax.Scan(result.Rows, true, result.Folds, token) : ComparisonSyntax.Empty,
                    InlineComparison.Build(result.Rows, token, options.IgnoreWhitespace), leases);
            }, token);
            token.ThrowIfCancellationRequested();
            retainedDetails[left.Id] = leases.Left;
            retainedDetails[right.Id] = leases.Right;
            comparison = result;
            leftSyntax = a;
            rightSyntax = b;
            inlineChanges = changes;
            ArrayKeys.IsVisible = result.Arrays != null;
            ShowResultSummary(result, order);
            DisplayRows();
            ScheduleSearch();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (JournalEntryExpiredException) when (!token.IsCancellationRequested)
        {
            SetSummary("Данные выбранного запроса уже удалены из журнала. Выберите другой запрос.", SummaryKind.Error);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            if (!token.IsCancellationRequested) SetSummary(ex.Message, SummaryKind.Error);
        }
        finally { if (pending == work) pending = null; }
    }

    private void ShowResultSummary(ExchangeDiff result, bool ignoreOrder)
    {
        var messages = new List<string>();
        if (result.Truncated) messages.Add("тело усечено при захвате");
        if (ignoreOrder && !result.IgnoreOrderApplied) messages.Add("для сравнения без порядка нужны два полных тела JSON");
        if (result.KeyWarning != null) messages.Add(result.KeyWarning);

        var kind = SummaryKind.Message;
        if (!result.Rows.Any(row => row.Changed))
        {
            if (messages.Count == 0) kind = result.Reordered ? SummaryKind.Reordered : SummaryKind.Match;
            messages.Insert(0, result.Reordered ? "Совпадает без учёта порядка" : "Различий нет");
        }
        SetSummary(string.Join(" · ", messages), kind);
    }

    private void SetSummary(string value, SummaryKind kind = SummaryKind.Message)
    {
        Summary.Text = value;
        SummaryBadge.IsVisible = value.Length > 0;
        MatchIcon.IsVisible = kind is SummaryKind.Match or SummaryKind.Reordered;
        SummaryBadge.Classes.Set("match", MatchIcon.IsVisible);
        SummaryBadge.Classes.Set("reordered", kind == SummaryKind.Reordered);
        Summary.Classes.Set("error", kind == SummaryKind.Error);
    }

    private void UpdateSettingsCaption(bool ignoreOrder)
    {
        var active = new List<string>(2);
        if (IgnoreWhitespace.IsChecked == true) active.Add("Без пробелов");
        if (ignoreOrder) active.Add("JSON без учёта порядка");
        SettingsCaption.Text = active.Count > 0 ? $"Настройки · {active.Count}" : "Настройки";
        ToolTip.SetTip(ComparisonSettings, active.Count > 0 ? string.Join(" · ", active) : "Настройки сравнения");
    }

    private void UpdateHeaders()
    {
        LeftDetails.Text = Details(Left);
        RightDetails.Text = Details(Right);
        LeftSearchButton.IsEnabled = Left != null;
        RightSearchButton.IsEnabled = Right != null;
        InlineSearchButton.IsEnabled = Left != null && Right != null;
        InlineDetails.Text = Left != null && Right != null ? $"− {LeftDetails.Text}    + {RightDetails.Text}" : "";
        UpdateComments();

        static string Details(Exchange? entry) => entry == null ? "" :
            $"#{entry.Id} · {entry.Request.Method} · {entry.JournalStatus} · {JournalFormat.FormatTime(entry.Started)} · {JournalFormat.FormatDuration(entry.DurationMs)}";
    }

    private void UpdateComments()
    {
        LeftComment.Text = Left?.Comment;
        RightComment.Text = Right?.Comment;
        LeftComment.IsVisible = !string.IsNullOrEmpty(LeftComment.Text);
        RightComment.IsVisible = !string.IsNullOrEmpty(RightComment.Text);
    }
}
