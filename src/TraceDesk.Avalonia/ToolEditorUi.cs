using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal static class ToolEditorUi
{
    internal static readonly string[] MatchModes = ["Exact", "Mask", "Regex"];
    internal static readonly string[] MatchLabels = ["Точный URL", "Маска", "Регулярное выражение"];
    internal static readonly string[] Methods = ["ANY", "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "CONNECT"];

    internal static Button Button(string label, Action? click, bool primary = false, string? icon = null)
    {
        var button = new Button { Content = label, Classes = { "tool" } };
        if (icon != null)
        {
            button.Content = Row(new IconGlyph { Kind = icon }, Label(label));
            AutomationProperties.SetName(button, label);
        }
        if (primary) button.Classes.Add("primary");
        if (click != null) button.Click += (_, _) => click();
        return button;
    }

    internal static Button IconButton(string icon, string label, Action click, double iconSize = 14)
    {
        var button = new Button { Content = new IconGlyph { Kind = icon, Width = iconSize, Height = iconSize }, Classes = { "tool", "iconOnly" } };
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => click();
        return button;
    }

    internal static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
    internal static TextBlock Note(string text = "") => new()
    {
        Text = text, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };

    internal static void Message(TextBlock status, string message, string color = "Muted")
    {
        status.Text = message;
        status.Bind(TextBlock.ForegroundProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(color));
    }

    internal static TextBox Input(string text, string name = "")
    {
        var box = new TextBox { Text = text, Classes = { "input" } };
        if (name.Length != 0) AutomationProperties.SetName(box, name);
        return box;
    }

    internal static ComboBox Choices(string[] choices, string selected, string name)
    {
        var combo = new ComboBox { ItemsSource = choices, SelectedIndex = Math.Max(0, Array.IndexOf(choices, selected)) };
        AutomationProperties.SetName(combo, name);
        return combo;
    }

    internal static ComboBox Method(string selected)
    {
        string value = selected is "" or "*" ? "ANY" : selected;
        return Choices(Methods.Contains(value) ? Methods : [.. Methods, value], value, "Метод");
    }

    internal static StackPanel Field(string title, Control field)
    {
        AutomationProperties.SetName(field, title);
        if (field is ComboBox combo) combo.HorizontalAlignment = HorizontalAlignment.Stretch;
        return new StackPanel { Spacing = 3, Children = { Note(title), field } };
    }

    internal static StackPanel Row(params Control[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    internal static TabItem Tab(string title, Control body) => new() { Header = title, Content = body };

    internal static Border Panel(Control content, string surface = "SurfaceAlt")
    {
        var panel = new Border { Child = content, Padding = new Thickness(12, 9), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        panel.Bind(Border.BackgroundProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(surface));
        panel.Bind(Border.BorderBrushProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line"));
        return panel;
    }

    internal static void Add(Grid grid, Control control, int row, int column = 0)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    internal static DockPanel Footer(TextBlock status, params Control[] actions)
    {
        var buttons = Row(actions);
        DockPanel.SetDock(buttons, Dock.Right);
        return new DockPanel { Children = { buttons, status } };
    }

    internal static bool IsSave(KeyEventArgs e) =>
        e.Key == Key.S && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    internal static bool IsEditableError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException or InvalidOperationException or JsonException;

    internal static string ErrorText(Exception ex) => ex is JsonException json
        ? $"Ошибка JSON в строке {(json.LineNumber ?? 0) + 1}, позиция {(json.BytePositionInLine ?? 0) + 1}."
        : ex.Message;

    internal static byte[] EditedBody(ToolTextEditor editor, byte[] original) =>
        editor.Text == Encoding.UTF8.GetString(original) ? original : Encoding.UTF8.GetBytes(editor.Text);

    internal static void FormatJson(ToolTextEditor editor, bool focus = true)
    {
        editor.ReplaceText(ExchangeDiff.FormatJson(editor.Text));
        if (focus) editor.Focus();
    }
}

internal sealed class ToolTextEditor : TextEditor
{
    private readonly FoldingManager? folding;
    private readonly JsonColors? jsonColors;
    private readonly global::Avalonia.Threading.DispatcherTimer foldTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    protected override Type StyleKeyOverride => typeof(TextEditor);

    internal ToolTextEditor(string name, bool editable, string language = "JSON", bool lineNumbers = false, bool? wordWrap = null)
    {
        AutomationProperties.SetName(this, name);
        IsReadOnly = !editable;
        ShowLineNumbers = lineNumbers;
        Bind(FontFamilyProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("CodeFont"));
        Bind(FontSizeProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("CodeFontSize"));
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        if (wordWrap is { } wrap) WordWrap = wrap;
        else Bind(WordWrapProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ToolWordWrap"));
        Bind(BackgroundProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Surface"));
        Bind(ForegroundProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Ink"));
        Bind(LineNumbersForegroundProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Muted"));
        TextArea.Bind(TextArea.SelectionBrushProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Selection"));
        TextArea.Bind(TextArea.SelectionForegroundProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SelectionInk"));
        Bind(SearchResultsBrushProperty,
            new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("InspectorSearchMatch"));
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.F || e.KeyModifiers != (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) return;
            e.Handled = true;
            if (SearchPanel is { } search && SelectionLength > 0 && !SelectedText.Contains('\n') && !SelectedText.Contains('\r'))
                search.SearchPattern = SelectedText;
            Find();
        }, RoutingStrategies.Tunnel);
        if (language is "JSON" or "JavaScript")
        {
            if (language == "JavaScript" && HighlightingManager.Instance.GetDefinition("JavaScript") is { } definition)
                TextArea.TextView.LineTransformers.Add(new ScriptColors(definition));
            if (language == "JSON")
            {
                jsonColors = new JsonColors();
                TextArea.TextView.LineTransformers.Add(jsonColors);
                folding = FoldingManager.Install(TextArea);
                foldTimer.Tick += (_, _) => { foldTimer.Stop(); RefreshFolds(); };
                TextChanged += (_, _) =>
                {
                    if (TopLevel.GetTopLevel(this) == null) return;
                    foldTimer.Stop();
                    foldTimer.Start();
                };
            }
        }
        AttachedToVisualTree += (_, _) => RefreshFolds();
        DetachedFromVisualTree += (_, _) => foldTimer.Stop();
        ActualThemeVariantChanged += (_, _) => TextArea.TextView.Redraw();
    }

    internal void Find()
    {
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null) return;
            UpdateLayout();
            if (SearchPanel is not { } search) return;
            search.Open();
            search.ApplyTemplate();
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!search.IsClosed && search.IsEffectivelyVisible) search.Reactivate();
            }, global::Avalonia.Threading.DispatcherPriority.Input);
        }, global::Avalonia.Threading.DispatcherPriority.Loaded);
    }

    internal void CloseFind()
    {
        if (SearchPanel is { IsClosed: false } search) search.Close();
    }

    internal void UseInspectorSearch()
    {
        // AvaloniaEdit creates the panel that tracks SearchResultsBrush when applying the editor template.
        TemplateApplied += (_, _) => ConfigureInspectorSearch(SearchPanel);
        if (SearchPanel is { } search) ConfigureInspectorSearch(search);
        SizeChanged += (_, _) => UpdateSearchWidth();
    }

    private void UpdateSearchWidth()
    {
        if (SearchPanel is { } search) search.Width = Math.Clamp(Bounds.Width - 16, 0, 351);
    }

    private void ConfigureInspectorSearch(SearchPanel search)
    {
        search.Classes.Add("inspectorSearch");
        UpdateSearchWidth();
        search.SearchOptionsChanged += (_, _) =>
            global::Avalonia.Threading.Dispatcher.UIThread.Post(UpdateInspectorMatch, global::Avalonia.Threading.DispatcherPriority.Background);
        search.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<Button>("PreviousMatch") is { } previous) previous.Click += (_, _) => search.FindPrevious();
            if (e.NameScope.Find<Button>("NextMatch") is { } next) next.Click += (_, _) => search.FindNext();
            if (e.NameScope.Find<Button>("CloseSearch") is { } close) close.Click += (_, _) => search.Close();
        };
    }

    internal void LoadInspectorText(string value, bool json = false)
    {
        foldTimer.Stop();
        folding?.Clear();
        ShowLineNumbers = json;
        if (jsonColors != null) jsonColors.Enabled = json;
        Text = value;
        Select(0, 0);
        ScrollToHome();
        TextArea.TextView.Redraw();
        UpdateInspectorMatch();
    }

    private void UpdateInspectorMatch()
    {
        if (SearchPanel is { IsClosed: false } search && !string.IsNullOrEmpty(search.SearchPattern))
            search.FindNext(SelectionLength == 0 ? 0 : SelectionStart);
    }

    internal bool HasFoldings
    {
        get
        {
            RefreshFolds();
            return folding?.AllFoldings.Any() == true;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ForegroundProperty) TextArea?.TextView.Redraw();
    }

    internal void ReplaceText(string value)
    {
        if (value != Text) Document.Replace(0, Document.TextLength, value);
    }

    internal void FoldAll(bool collapse)
    {
        RefreshFolds();
        if (folding == null) return;
        foreach (var item in folding.AllFoldings) item.IsFolded = collapse;
    }

    private void RefreshFolds()
    {
        if (folding == null) return;
        if (jsonColors?.Enabled == false || Document.TextLength > 4 * 1024 * 1024) { folding.Clear(); return; }
        var spans = new List<NewFolding>();
        var containers = new Stack<(int Offset, int Line)>();
        foreach (var line in Document.Lines)
        {
            string value = Document.GetText(line);
            bool quoted = false;
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (quoted && ch == '\\') { i++; continue; }
                if (ch == '"') { quoted = !quoted; continue; }
                if (quoted) continue;
                if (ch is '{' or '[') containers.Push((line.Offset + i, line.LineNumber));
                if ((ch is '}' or ']') && containers.TryPop(out var start) && start.Line != line.LineNumber)
                    spans.Add(new NewFolding(start.Offset + 1, line.Offset + i) { Name = "…" });
            }
        }
        folding.UpdateFoldings(spans.OrderBy(span => span.StartOffset), -1);
    }

    private sealed class ScriptColors(IHighlightingDefinition definition) : HighlightingColorizer(definition)
    {
        protected override void ApplyColorToElement(VisualLineElement element, HighlightingColor color)
        {
            var (resource, weight, style) = color.Name switch
            {
                "Digits" => ("JsonNumber", FontWeight.SemiBold, FontStyle.Normal),
                "JavaScriptKeyWords" => ("JsonKey", FontWeight.SemiBold, FontStyle.Normal),
                "Comment" => ("Muted", FontWeight.Normal, FontStyle.Italic),
                "String" or "Character" or "Regex" => ("JsonString", FontWeight.Normal, FontStyle.Normal),
                "JavaScriptIntrinsics" or "JavaScriptLiterals" or "JavaScriptGlobalFunctions" =>
                    ("JsonLiteral", FontWeight.Normal, FontStyle.Normal),
                _ => ("Ink", FontWeight.Normal, FontStyle.Normal)
            };
            var properties = element.TextRunProperties;
            properties.SetForegroundBrush(DiffText.BrushFor(resource));
            var font = properties.Typeface;
            properties.SetTypeface(new Typeface(font.FontFamily, style, weight, font.Stretch));
        }
    }

    private sealed class JsonColors : DocumentColorizingTransformer
    {
        internal bool Enabled { get; set; } = true;
        private static readonly Regex JsonTokens = new(
            """(?<key>"(?:[^"\\]|\\.)*"(?=\s*:))|(?<string>"(?:[^"\\]|\\.)*")|(?<number>-?\b[0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?)|(?<literal>\b(?:true|false|null)\b)""",
            RegexOptions.Compiled);

        protected override void ColorizeLine(DocumentLine line)
        {
            if (!Enabled || line.Length > 90_000) return;
            foreach (Match token in JsonTokens.Matches(CurrentContext.Document.GetText(line)))
            {
                var name = token.Groups["key"].Success ? "JsonKey" : token.Groups["string"].Success ? "JsonString" :
                    token.Groups["number"].Success ? "JsonNumber" : token.Value == "null" ? "JsonNull" : "JsonLiteral";
                ChangeLinePart(line.Offset + token.Index, line.Offset + token.Index + token.Length,
                    element => element.TextRunProperties.SetForegroundBrush(DiffText.BrushFor(name)));
            }
        }
    }
}
