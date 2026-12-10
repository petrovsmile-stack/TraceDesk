using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class MapRuleEditor : Grid
{
    private readonly ScrollViewer parameters = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    protected override Size MeasureOverride(Size availableSize)
    {
        parameters.MaxHeight = availableSize.Height * 0.42;
        return base.MeasureOverride(availableSize);
    }

    internal MapRuleEditor(Window owner, RuleEngine engine, MapRule rule, bool editing, Exchange? entry,
        Action<MapRule> saved, Action close, ApiEditorHintContext? apiHints = null)
    {
        Margin = new Thickness(12, 8, 12, 10);
        RowDefinitions = new RowDefinitions("Auto,*,Auto");
        RowSpacing = 8;
        var heading = Label(editing ? "Редактирование подмены" : "Новая подмена");
        heading.FontSize = 19;
        heading.FontWeight = FontWeight.SemiBold;
        var fields = new ToolRuleFields(rule, rule.UrlExpression, rule.Pattern == null ? "Regex" : rule.MatchKind, script: false);
        var http = Input(rule.Status.ToString());
        http.Width = 100;
        http.HorizontalAlignment = HorizontalAlignment.Left;
        var delay = Input(rule.DelayMs.ToString(), "Задержка ответа, мс");
        delay.Width = 138;
        var warning = new ToolDisabledWarning(engine, RuleTool.Maps, _ => fields.Enabled.IsChecked == true);
        fields.Enabled.IsCheckedChanged += (_, _) => warning.Refresh();
        var delayError = Note();
        delayError.IsVisible = false;
        var metadata = new StackPanel { Spacing = 6, Children = { heading,
            Row(Field("HTTP-статус", http), Field("Задержка ответа, мс", delay)), delayError, fields.View, warning } };
        parameters.Content = metadata;
        Add(this, parameters, 0);

        var status = Note();
        var body = new ToolTextEditor("Тело ответа", editable: true);
        var headers = new HeaderEditor(rule.Headers);
        string? baseline = editing ? JsonSerializer.Serialize(rule) : null;
        bool lastEnabled = rule.Enabled;
        bool missing = false;
        bool originalUnavailable = false;
        byte[] raw = [];
        try
        {
            raw = editing ? engine.ReadMapBodyForEditor(rule) : entry?.Response.Body ?? [];
            missing = !editing && entry?.ResponseTruncated == true;
        }
        catch (Exception ex) when (IsEditableError(ex))
        {
            missing = originalUnavailable = true;
            Message(status, ErrorText(ex) + " Введите новое тело ответа.", "Error");
        }
        body.Text = Encoding.UTF8.GetString(raw);
        var format = Button("Форматировать JSON", () => Run(() => FormatJson(body)), icon: "Script");
        var transform = IconButton("JsonBraces", "Преобразовать JSON", async () =>
        {
            string source = body.Text;
            var result = await JsonToolTransform.Show(owner, source);
            if (result != null)
            {
                body.ReplaceText(result);
                body.Focus();
            }
        });
        var bodyTools = new WrapPanel { ItemSpacing = 5, LineSpacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        Control bodyView = body;
        if (apiHints != null)
        {
            var hints = new ApiEditorHints(apiHints, () =>
            {
                bool concrete = fields.MatchKind == "Exact" && fields.MethodValue != "ANY";
                int.TryParse(http.Text, out int statusCode);
                return new(concrete ? fields.MethodValue : entry?.Request.Method ?? "",
                    concrete ? fields.Url : entry?.Request.Url ?? "", true, statusCode, ApiHintsText.ContentType(headers.Draft()));
            }, body, () => !missing);
            metadata.Children.Add(hints);
            fields.Changed += hints.Refresh;
            http.TextChanged += (_, _) => hints.Refresh();
            headers.Changed += hints.Refresh;
            bodyTools.Children.Add(hints.ValuesButton);
            bodyView = hints.BodyView;
        }
        bodyTools.Children.Add(format);
        bodyTools.Children.Add(transform);
        var bodyPanel = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 4 };
        Add(bodyPanel, bodyTools, 0);
        Add(bodyPanel, bodyView, 1);
        var tabs = new TabControl
        {
            ItemsSource = new[] { Tab("Тело ответа", bodyPanel), Tab("Заголовки", headers) },
            SelectedIndex = 0
        };
        Add(this, tabs, 1);
        var closeButton = Button(editing ? "Закрыть" : "Отмена", close, icon: "Close");
        var save = Button("Сохранить", null, primary: true, icon: "Save");
        Add(this, Footer(status, closeButton, save), 2);

        var savedFields = ReadFields();
        var savedBody = body.Text;
        var savedHeaders = headers.Draft().ToArray();
        bool newFromExchange = !editing && entry != null;
        void RefreshSave() => save.IsEnabled = newFromExchange || (originalUnavailable && !missing)
            || ReadFields() != savedFields || body.Text != savedBody || !headers.Draft().SequenceEqual(savedHeaders);
        (string Name, string Url, string Method, string Match, bool Enabled, string Http, string Delay) ReadFields()
        {
            var draft = fields.Draft;
            return (draft.Name, draft.Url, draft.Method, draft.Match, draft.Enabled, http.Text?.Trim() ?? "", delay.Text?.Trim() ?? "");
        }
        RefreshSave();
        save.Click += (_, _) => Run(Save);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!IsSave(e)) return;
            e.Handled = true;
            Run(Save);
        }, RoutingStrategies.Tunnel);

        if (missing && !originalUnavailable) Message(status, "Захвачено только начало ответа. Введите полное тело.", "Error");
        else if (!missing) ShowHint();
        fields.Changed += () => { RefreshSave(); if (!missing) ShowHint(); };
        http.TextChanging += (_, _) => { RefreshSave(); if (!missing) ShowHint(); };
        delay.TextChanging += (_, _) => { delayError.IsVisible = false; RefreshSave(); };
        headers.Changed += RefreshSave;
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && IsVisible && !missing) ShowHint(); };
        body.TextChanged += (_, _) =>
        {
            bool hadMissingBody = missing;
            missing = false;
            RefreshSave();
            if (hadMissingBody || status.Text == "Подмена сохранена." ||
                status.Text?.StartsWith("При таком методе", StringComparison.Ordinal) == true)
                ShowHint();
        };

        void ShowHint()
        {
            var set = engine.Read();
            string hint = fields.Enabled.IsChecked != true ? "Правило будет сохранено выключенным." :
                set.MapsEnabled ? "Подмена применится при следующем подходящем запросе." : "";
            if (set.MapsEnabled && fields.Enabled.IsChecked == true)
            {
                var previous = set.Maps.TakeWhile(item => item.Id != rule.Id).FirstOrDefault(CoversDraft);
                if (previous != null) hint = $"Сначала сработает правило «{previous.Name}».";
                else if (body.Text.Length != 0 && (http.Text?.Trim() is "204" or "205" or "304" || fields.MethodValue == "HEAD"))
                    hint = "При таком методе или статусе HTTP клиент получает только заголовки.";
            }
            Message(status, hint);
        }

        bool CoversDraft(MapRule item)
        {
            if (!item.Enabled || (item.Method != "ANY" && item.Method != fields.MethodValue)) return false;
            if ((item.Pattern == null ? "Regex" : item.MatchKind) == fields.MatchKind && item.UrlExpression == fields.Url)
                return true;
            if (fields.MatchKind != "Exact") return false;
            try { return item.MatchesUrl(fields.Url); }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException) { return false; }
        }

        void Run(Action operation)
        {
            try { operation(); }
            catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); }
        }

        void Save()
        {
            if (!save.IsEnabled) return;
            if (missing) throw new InvalidOperationException("Введите полное тело ответа.");
            if (!int.TryParse(http.Text, out int code) || code is < 200 or > 599)
            {
                http.Focus();
                throw new ArgumentException("Введите HTTP-статус от 200 до 599.");
            }
            if (!int.TryParse(delay.Text, out int delayMs) || delayMs < 0)
            {
                string text = "Введите целую задержку от 0 до 2147483647 мс.";
                Message(delayError, text, "Error");
                delayError.IsVisible = true;
                delay.Focus();
                delay.BringIntoView();
                throw new ArgumentException(text);
            }
            var updated = new MapRule { Id = rule.Id, Host = rule.Host, Path = rule.Path, Status = code, DelayMs = delayMs };
            fields.Apply(updated);
            if (rule.Pattern != null || fields.MatchKind != "Regex" || fields.Url != rule.UrlExpression)
            {
                updated.Pattern = fields.Url;
                updated.MatchKind = fields.MatchKind;
            }
            var current = engine.Read().Maps.Find(item => item.Id == rule.Id);
            if (baseline != null)
            {
                if (current == null) throw new InvalidOperationException("Правило удалено из списка подмен.");
                bool enabled = current.Enabled;
                current.Enabled = lastEnabled;
                if (JsonSerializer.Serialize(current) != baseline ||
                    (!originalUnavailable && !engine.ReadMapBodyForEditor(current).AsSpan().SequenceEqual(raw)))
                    throw new InvalidOperationException("Правило изменилось после открытия. Откройте актуальную версию из списка подмен.");
                if (updated.Enabled == lastEnabled) updated.Enabled = enabled;
                if (!originalUnavailable) updated.FilePath = current.FilePath;
            }
            updated.Headers = headers.Read();
            if (!string.IsNullOrWhiteSpace(body.Text) && updated.Headers.Any(header =>
                header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) &&
                header.Value.Contains("json", StringComparison.OrdinalIgnoreCase)))
            {
                try { using var json = JsonDocument.Parse(body.Text); }
                catch (JsonException) { tabs.SelectedIndex = 0; body.Focus(); throw; }
            }
            var bytes = EditedBody(body, raw);
            engine.SaveMap(updated, bytes);
            raw = bytes;
            missing = originalUnavailable = false;
            rule = updated;
            baseline = JsonSerializer.Serialize(updated);
            lastEnabled = updated.Enabled;
            fields.Enabled.IsChecked = updated.Enabled;
            newFromExchange = false;
            savedFields = ReadFields();
            savedBody = body.Text;
            savedHeaders = headers.Draft().ToArray();
            RefreshSave();
            heading.Text = "Редактирование подмены";
            closeButton.Content = "Закрыть";
            saved(updated);
            Message(status, "Подмена сохранена.", "SocketOutgoing");
        }
    }
}
