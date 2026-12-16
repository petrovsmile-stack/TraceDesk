using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    private sealed record Snapshot(Packet Request, Packet Response, bool RequestPartial, bool ResponsePartial,
        string Description, bool Local)
    {
        internal static Snapshot Capture(Exchange source)
        {
            var (request, response, description) = ToolScriptPreview.Capture(source);
            return new(request, response, source.RequestTruncated || request.Body.LongLength < source.RequestBytes,
                source.ResponseTruncated || response.Body.LongLength < source.ResponseBytes || response.TransferError != null,
                description, source.Note.Contains("Локальная подмена:", StringComparison.Ordinal));
        }
    }

    private void UpdateSampleText()
    {
        if (sample == null || entry == null) return;
        var request = sample.Request;
        string description = $"Образец № {entry.Id}  ·  {entry.JournalStatus}";
        if (ruleFields.Url != request.Url || (ruleFields.MethodValue != "ANY" && ruleFields.MethodValue != request.Method))
            description += $"  ·  {request.Method}  {request.Url}";
        if (sample.RequestPartial || sample.ResponsePartial) description = "Неполное тело · " + description;
        Message(sampleText, description, "Ink");
        ToolTip.SetTip(chooseSample, "Выбрать другой образец из журнала\n" + sample.Description);
    }

    private async void Load(Exchange? source)
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = new();
        var token = loading.Token;
        entry = null;
        copyRevision++;
        copyStatus.Text = "";
        sample = null;
        display = null;
        collection = null;
        SampleChanged?.Invoke();
        draftSource = selectedField = null;
        available = prepared = [];
        preview = null;
        search.Text = "";
        openSample.IsVisible = removeSample.IsVisible = false;
        AutomationProperties.SetName(chooseSample, "Выбрать образец…");
        ToolTip.SetTip(chooseSample, "Выбрать образец из журнала для проверки без отправки по сети");
        Message(sampleText, source == null ? "Выбрать образец…" : "Загрузка образца…");
        Rebuild();
        if (source == null) return;
        try
        {
            var snapshot = await Task.Run(() => Snapshot.Capture(source), token);
            if (disposed || token.IsCancellationRequested) return;
            entry = source;
            sample = snapshot;
            UpdateTabs();
            SampleChanged?.Invoke();
            UpdateSampleText();
            openSample.IsVisible = removeSample.IsVisible = true;
            AutomationProperties.SetName(chooseSample, "Выбрать другой…");
            if (snapshot.Local && IsResponse) Rebuild();
            else Schedule(false);
        }
        catch (Exception ex)
        {
            if (disposed || token.IsCancellationRequested) return;
            Message(sampleText, "Запись недоступна · выберите другой образец", "Error");
            ToolTip.SetTip(sampleText, ErrorText(ex));
        }
    }

    private static Window Dialog(string title, Control content) => new()
    {
        Title = title, Width = 900, Height = 580, MinWidth = 540, MinHeight = 340,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = content
    };

    private async void ChooseSample()
    {
        var query = Input("", "Поиск образца");
        query.Watermark = "Номер, метод, URL или статус";
        var filter = Choices(["По методу и URL правила", "Все записи"], "По методу и URL правила", "Отбор записей");
        var list = new ListBox
        {
            Classes = { "pauseList" },
            ItemTemplate = new FuncDataTemplate<Exchange>((row, _) =>
            {
                if (row == null) return null;
                var url = Line(row.Request.Url);
                ToolTip.SetTip(url, row.Request.Url);
                return Columns("68,70,*,68,130", Line($"#{row.Id}", "Muted"), Line(row.Request.Method, "Accent"),
                    url, Line(row.JournalStatus), Line(row.RequestTruncated || row.ResponseTruncated ||
                        row.Response.TransferError != null ? "Неполное тело" : JournalFormat.FormatTime(row.Started), "Muted"));
            })
        };
        AutomationProperties.SetName(list, "Записи журнала");
        var panel = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8 };
        var dialog = Dialog("Выбрать образец из журнала", panel);
        var summary = Note("Загрузка журнала…");
        var confirm = Button("Выбрать", Confirm, primary: true);
        confirm.IsEnabled = false;
        Add(panel, Columns("*,Auto", query, filter), 0);
        Add(panel, list, 1);
        Add(panel, Footer(summary, Button("Отмена", () => dialog.Close()), confirm), 2);
        list.SelectionChanged += (_, _) => confirm.IsEnabled = list.SelectedItem != null;
        list.DoubleTapped += (_, _) => Confirm();
        list.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter) { args.Handled = true; Confirm(); }
        };
        void Confirm()
        {
            if (list.SelectedItem is Exchange row) dialog.Close(row);
        }
        Exchange[]? rows = null;
        using var lifetime = new CancellationTokenSource();
        CancellationTokenSource? matching = null;
        var lifetimeToken = lifetime.Token;
        dialog.Closed += (_, _) => { lifetime.Cancel(); matching?.Cancel(); };
        async void Refresh()
        {
            if (rows is not { } loaded || lifetimeToken.IsCancellationRequested) return;
            matching?.Cancel();
            using var work = new CancellationTokenSource();
            matching = work;
            var token = work.Token;
            var all = filter.SelectedIndex == 1;
            var text = query.Text?.Trim() ?? "";
            var fields = ruleFields.Draft;
            list.ItemsSource = null;
            confirm.IsEnabled = false;
            try
            {
                await Task.Delay(130, token);
                var result = await Task.Run(() =>
                {
                    List<Exchange> found = [];
                    for (int i = loaded.Length - 1; i >= 0; i--)
                    {
                        token.ThrowIfCancellationRequested();
                        var row = loaded[i];
                        if (row.IsTunnel || row.IsTlsFailure || row.IsWebSocket) continue;
                        if (!all && ((fields.Method != "ANY" && fields.Method != row.Request.Method) ||
                            !UrlMatcher.Matches(row.Request.Url, fields.Url, fields.Match))) continue;
                        if (text.Length != 0 && !row.UrlContains(text) && !row.Request.Method.Contains(text, StringComparison.OrdinalIgnoreCase)
                            && !row.Id.ToString().Contains(text.TrimStart('#')) && !row.JournalStatus.Contains(text)) continue;
                        found.Add(row);
                    }
                    return found;
                }, token);
                if (token.IsCancellationRequested || lifetimeToken.IsCancellationRequested) return;
                list.ItemsSource = result;
                if (result.Count > 0) list.SelectedIndex = 0;
                Message(summary, result.Count == 0 ? "Совпадений нет. Измените поиск или выберите «Все записи»."
                    : $"Записей {result.Count:N0} · настроенные изменения и условия сохранятся.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
            { Message(summary, "Проверьте условие URL или выберите «Все записи».", "Error"); }
            finally { if (matching == work) matching = null; }
        }
        query.TextChanging += (_, _) => Refresh();
        filter.SelectionChanged += (_, _) => Refresh();
        dialog.Opened += async (_, _) =>
        {
            query.Focus();
            try
            {
                rows = await Task.Run(journal, lifetimeToken);
                Refresh();
            }
            catch (Exception ex)
            {
                if (!lifetimeToken.IsCancellationRequested) Message(summary, ErrorText(ex), "Error");
            }
        };
        var chosen = await WindowChrome.ShowDialog<Exchange?>(dialog, owner, "Journal");
        if (chosen != null && !disposed) Load(chosen);
    }

    internal async Task ShowComparison()
    {
        if (sample is not { } shot || preview is not { Request: { } req, Response: { } res } || invalidDraft != null)
        {
            Message(result, invalidDraft ?? "Дождитесь проверки на образце.", "Error");
            return;
        }
        var original = new Exchange { Request = shot.Request, Response = shot.Response };
        var updated = new Exchange { Request = req, Response = res };
        var left = new DiffText();
        var right = new DiffText { RightSide = true };
        left.UpdatePalette();
        right.UpdatePalette();
        _ = new ComparisonRowLayout(left, right);
        var side = Choices(["Запрос", "Ответ"], IsResponse ? "Ответ" : "Запрос", "Этап сравнения");
        var status = Note();
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 6, Margin = new Thickness(10) };
        var dialog = Dialog("Сравнить до и после · без отправки по сети", body);
        Add(body, Columns("Auto,*", side, Line(shot.Description)), 0);
        Add(body, Columns("*,*", Heading("До изменений"), Heading("После изменений")), 1);
        Add(body, Columns("*,*", left, right), 2);
        Add(body, Footer(status, Button("Закрыть", () => dialog.Close())), 3);
        CancellationTokenSource? pending = null;
        dialog.Closed += (_, _) => pending?.Cancel();
        async void Refresh()
        {
            pending?.Cancel();
            using var work = new CancellationTokenSource();
            pending = work;
            var token = work.Token;
            int index = side.SelectedIndex;
            Message(status, "Сравнение…");
            try
            {
                var (rows, changes) = await Task.Run(() =>
                {
                    List<ComparedLine> lines = [];
                    for (int i = 0; i <= 2; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (i == 2 && (index == 1 ? shot.ResponsePartial : shot.RequestPartial))
                        {
                            lines.Add(new(null, "Неполное тело · без проверки", null, "Неполное тело · без проверки"));
                            continue;
                        }
                        var part = ExchangeDiff.Build(original, updated, new(index, i, ComparisonMode.FullText), null, token);
                        lines.AddRange(part.Rows);
                        if (i == 1) lines.Add(new(null, "", null, ""));
                    }
                    return (lines, InlineComparison.Build(lines, token, false));
                }, token);
                if (token.IsCancellationRequested) return;
                left.SetRows(rows, ComparisonSyntax.Empty, changes);
                right.SetRows(rows, ComparisonSyntax.Empty, changes);
                Message(status, $"Изменено строк — {rows.Count(x => x.Changed)}");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) Message(status, ErrorText(ex), "Error"); }
            finally { if (pending == work) pending = null; }
        }
        side.SelectionChanged += (_, _) => Refresh();
        dialog.Opened += (_, _) => Refresh();
        await WindowChrome.ShowDialog(dialog, owner, "Compare");
    }
}
