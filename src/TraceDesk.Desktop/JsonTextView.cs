using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;

namespace TraceDesk.Desktop;

/// <summary>Selectable JSON text. Coloring only changes rendered glyphs, never the editor document.</summary>
internal sealed class JsonTextView : TextEditor
{
    internal const int ColorLimit = 512 * 1024;
    private readonly TokenColors colors;

    internal FoldingManager? Folds { get; }

    public JsonTextView(bool editable = false, bool multipleValues = false, bool folding = false)
    {
        IsReadOnly = !editable;
        SetResourceReference(FontFamilyProperty, "CodeFont");
        FontSize = 12.5;
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "JsonPunctuation");
        TextArea.SetResourceReference(ICSharpCode.AvalonEdit.Editing.TextArea.SelectionBrushProperty, "Selection");
        TextArea.SetResourceReference(ICSharpCode.AvalonEdit.Editing.TextArea.SelectionForegroundProperty, "SelectionInk");
        colors = new TokenColors(this);
        foreach (var entry in Palette)
            SetResourceReference(entry.Value, entry.Key);
        Padding = new Thickness(8);
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        SetResourceReference(WordWrapProperty,"DataWrapEnabled");
        SetResourceReference(HorizontalScrollBarVisibilityProperty,"DataHorizontalScroll");
        TextArea.TextView.LineTransformers.Add(colors);
        if (folding)
        {
            Folds = FoldingManager.Install(TextArea);
            var menu = new ContextMenu();
            foreach (var (label, collapse) in new[] { ("Свернуть всё", true), ("Развернуть всё", false) })
            {
                var item = new MenuItem { Header = label, Icon = new IconGlyph { Kind = collapse ? IconKind.Collapse : IconKind.Expand } };
                item.Click += (_, _) => SetAllFolded(collapse);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            if (editable) menu.Items.Add(new MenuItem { Header = "Вырезать", Icon = new IconGlyph { Kind = IconKind.Cut }, Command = ApplicationCommands.Cut, CommandTarget = TextArea });
            menu.Items.Add(new MenuItem { Header = "Копировать", Icon = new IconGlyph { Kind = IconKind.Copy }, Command = System.Windows.Input.ApplicationCommands.Copy, CommandTarget = TextArea });
            if (editable) menu.Items.Add(new MenuItem { Header = "Вставить", Icon = new IconGlyph { Kind = IconKind.Paste }, Command = ApplicationCommands.Paste, CommandTarget = TextArea });
            ContextMenu = menu;
        }

        // Coalesce typing before validating the whole document. Stale offsets must never color a new edit.
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        void Refresh()
        {
            timer.Stop();
            List<NewFolding>? ranges = Folds == null ? null : [];
            colors.Spans = Document.TextLength <= ColorLimit ? Scan(Text, multipleValues, ranges, IsPartialPreview) : [];
            if (ranges != null) Folds!.UpdateFoldings(ranges.OrderBy(range => range.StartOffset), -1);
            TextArea.TextView.Redraw();
        }
        timer.Tick += (_, _) => Refresh();
        TextChanged += (_, _) =>
        {
            colors.Spans = [];
            if (IsReadOnly || Document.TextLength > ColorLimit) Folds?.Clear();
            timer.Stop();
            if (Document.TextLength > ColorLimit) { TextArea.TextView.Redraw(); return; }
            if (IsReadOnly) Refresh();
            else timer.Start();
        };
        Unloaded += (_, _) => timer.Stop();
        Loaded += (_, _) => { if (editable && colors.Spans.Length == 0) Refresh(); };
    }

    private sealed class BodySearchLabels : ICSharpCode.AvalonEdit.Search.Localization
    {
        public override string FindPreviousText => "Предыдущее совпадение";
        public override string FindNextText => "Следующее совпадение";
        public override string MatchCaseText => "Учитывать регистр";
        public override string MatchWholeWordsText => "Только слова целиком";
        public override string UseRegexText => "Регулярное выражение";
        public override string ErrorText => "Ошибка в выражении: ";
        public override string NoMatchesFoundText => "Нет совпадений";
    }

    internal bool IsPartialPreview { get; set; }

    internal void SetAllFolded(bool collapsed)
    {
        if (Folds == null) return;
        foreach (var range in Folds.AllFoldings) range.IsFolded = collapsed;
    }

    internal SearchPanel InstallBodySearch(UIElement scope) => InstallTextSearch(this, scope);

    internal static SearchPanel InstallTextSearch(TextEditor editor, UIElement scope)
    {
        var search = SearchPanel.Install(editor);
        search.Style = (Style)editor.FindResource("BodySearchPanel");
        search.Localization = new BodySearchLabels();
        (int Offset, int Length)[] matches = [];
        void UpdateMatchPosition()
        {
            if (matches.Length == 0 || search.IsClosed) return;
            int index = Array.BinarySearch(matches, (editor.SelectionStart, editor.SelectionLength));
            search.Tag = $"{Math.Max(0, index + 1)} из {matches.Length}";
        }
        var refreshCount = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        refreshCount.Tick += (_, _) =>
        {
            refreshCount.Stop();
            if (search.IsClosed || string.IsNullOrEmpty(search.SearchPattern) || editor.Document == null) return;
            try
            {
                var mode = search.UseRegex ? SearchMode.RegEx : SearchMode.Normal;
                var strategy = SearchStrategyFactory.Create(search.SearchPattern, !search.MatchCase, search.WholeWords, mode);
                matches = strategy.FindAll(editor.Document, 0, editor.Document.TextLength)
                    .Select(match => (match.Offset, match.Length)).ToArray();
                if (matches.Length == 0) search.Tag = "Нет совпадений";
                else UpdateMatchPosition();
            }
            catch (SearchPatternException) { search.Tag = "Ошибка в regex"; }
        };
        void ScheduleCount()
        {
            refreshCount.Stop();
            matches = [];
            search.Tag = null;
            if (!search.IsClosed && !string.IsNullOrEmpty(search.SearchPattern)) refreshCount.Start();
        }
        search.SearchOptionsChanged += (_, _) => ScheduleCount();
        search.Loaded += (_, _) => ScheduleCount();
        search.Unloaded += (_, _) =>
        {
            refreshCount.Stop();
            matches = [];
        };
        editor.TextArea.SelectionChanged += (_, _) => UpdateMatchPosition();
        editor.TextArea.Caret.PositionChanged += (_, _) => UpdateMatchPosition();
        editor.TextChanged += (_, _) => ScheduleCount();
        scope.CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, e) =>
        {
            search.Open();
            search.Reactivate();
            e.Handled = true;
        }));
        return search;
    }

    internal readonly record struct TokenSpan(int Start, int End, JsonTokenType Kind);

    internal static TokenSpan[] Scan(string source, bool multipleValues = false, List<NewFolding>? ranges = null,
        bool partial = false, bool allowTrailingCommas = false, int colorLimit = ColorLimit)
    {
        if (source.Length == 0 || source.Length > colorLimit) return [];
        var bytes = Encoding.UTF8.GetBytes(source);
        var reader = new Utf8JsonReader(bytes, isFinalBlock: !partial, new JsonReaderState(new JsonReaderOptions
        {
            AllowMultipleValues = multipleValues,
            AllowTrailingCommas = allowTrailingCommas,
            MaxDepth = 256
        }));
        var result = new List<TokenSpan>();
        var containers = new Stack<int>();
        int byteOffset = 0, charOffset = 0;
        try
        {
            while (reader.Read())
            {
                int start = (int)reader.TokenStartIndex;
                charOffset += Encoding.UTF8.GetCharCount(bytes.AsSpan(byteOffset, start - byteOffset));
                byteOffset = start;
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    if (ranges != null) containers.Push(charOffset);
                    continue;
                }
                if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    if (ranges != null)
                    {
                        int open = containers.Pop();
                        if (source.AsSpan(open, charOffset - open).Contains('\n'))
                            ranges.Add(new NewFolding(open, charOffset + 1) { Name = source[open] == '{' ? "{…}" : "[…]" });
                    }
                    continue;
                }
                int length = reader.ValueSpan.Length + (reader.TokenType is JsonTokenType.PropertyName or JsonTokenType.String ? 2 : 0);
                int end = charOffset + Encoding.UTF8.GetCharCount(bytes.AsSpan(start, length));
                result.Add(new(charOffset, end, reader.TokenType));
                byteOffset = start + length;
                charOffset = end;
            }
        }
        catch (JsonException) { ranges?.Clear(); return []; }
        return result.ToArray();
    }

    private static readonly Dictionary<string, DependencyProperty> Palette = new[] {
        "JsonKey", "JsonString", "JsonNumber", "JsonLiteral", "JsonNull"
    }.ToDictionary(key => key, key => DependencyProperty.Register(key + "Brush", typeof(Brush), typeof(JsonTextView),
        new FrameworkPropertyMetadata(Brushes.Black, (sender, _) => ((JsonTextView)sender).TextArea?.TextView.Redraw())));

    internal Brush TokenBrush(JsonTokenType kind) => (Brush)GetValue(Palette[TokenBrushKey(kind)]);

    internal static string TokenBrushKey(JsonTokenType kind) => kind switch
    {
        JsonTokenType.PropertyName => "JsonKey",
        JsonTokenType.String => "JsonString",
        JsonTokenType.Number => "JsonNumber",
        JsonTokenType.True or JsonTokenType.False => "JsonLiteral",
        JsonTokenType.Null => "JsonNull",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
    private sealed class TokenColors(JsonTextView owner) : DocumentColorizingTransformer
    {
        public TokenSpan[] Spans { get; set; } = [];
        protected override void ColorizeLine(DocumentLine line)
        {
            if (line.Length > 16 * 1024) return;
            int left = 0, right = Spans.Length;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (Spans[mid].Start < line.Offset) left = mid + 1;
                else right = mid;
            }
            for (int i = left; i < Spans.Length && Spans[i].Start < line.EndOffset; i++)
            {
                var span = Spans[i];
                if (span.End <= line.EndOffset)
                    ChangeLinePart(span.Start, span.End, element => element.TextRunProperties.SetForegroundBrush(owner.TokenBrush(span.Kind)));
            }
        }
    }
}
