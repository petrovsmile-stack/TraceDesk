using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;

namespace TraceDesk.Desktop;

internal sealed class ScriptCodeEditor : TextEditor
{
    internal ScriptCodeEditor(string code, string label)
    {
        Text = code;
        ShowLineNumbers = true;
        Padding = new Thickness(8);
        FontSize = 13;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("JavaScript");
        AutomationProperties.SetName(this, label);
        SetResourceReference(WordWrapProperty, "DataWrapEnabled");
        SetResourceReference(HorizontalScrollBarVisibilityProperty, "DataHorizontalScroll");
        SetResourceReference(FontFamilyProperty, "CodeFont");
        SetResourceReference(ForegroundProperty, "Ink");
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(LineNumbersForegroundProperty, "Muted");
        TextArea.SetResourceReference(TextArea.SelectionBrushProperty, "Selection");
        TextArea.SetResourceReference(TextArea.SelectionForegroundProperty, "SelectionInk");
    }

    protected override IVisualLineTransformer CreateColorizer(IHighlightingDefinition syntaxHighlighting) =>
        new ScriptColorizer(this, syntaxHighlighting);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty) TextArea?.TextView.Redraw();
    }

    private sealed class ScriptColorizer(ScriptCodeEditor editor, IHighlightingDefinition definition)
        : HighlightingColorizer(definition)
    {
        protected override void ApplyColorToElement(VisualLineElement element, HighlightingColor color)
        {
            base.ApplyColorToElement(element, color);
            var (resource, weight, style) = color.Name switch
            {
                "Digits" => ("JsonNumber", FontWeights.SemiBold, FontStyles.Normal),
                "JavaScriptKeyWords" => ("JsonKey", FontWeights.SemiBold, FontStyles.Normal),
                "Comment" => ("Muted", FontWeights.Normal, FontStyles.Italic),
                "String" or "Character" or "Regex" => ("JsonString", FontWeights.Normal, FontStyles.Normal),
                "JavaScriptIntrinsics" or "JavaScriptLiterals" or "JavaScriptGlobalFunctions" =>
                    ("JsonLiteral", FontWeights.Normal, FontStyles.Normal),
                _ => ("Ink", FontWeights.Normal, FontStyles.Normal)
            };
            if (editor.TryFindResource(resource) is Brush brush)
                element.TextRunProperties.SetForegroundBrush(brush);
            var font = element.TextRunProperties.Typeface;
            element.TextRunProperties.SetTypeface(new Typeface(font.FontFamily, style, weight, font.Stretch));
        }
    }
}
