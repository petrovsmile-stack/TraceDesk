using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    private (Button Choose, Button Open, Button Remove) BuildSampleButtons()
    {
        var choose = Button("Выбрать образец…", ChooseSample);
        choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        choose.Content = Columns("Auto,*", new IconGlyph { Kind = "File" }, sampleText);
        choose.Margin = new Thickness(6, 0, 0, 0);
        var open = IconButton("Journal", "В журнал", () => { if (entry != null) openJournal(entry); });
        ToolTip.SetTip(open, "Открыть образец в журнале");
        var remove = IconButton("Close", "Убрать образец", () => Load(null));
        return (choose, open, remove);
    }

    private Control BuildHeaderTabs()
    {
        showActions.Content = Row(new IconGlyph { Kind = "LayoutBottom" }, Label("К образцу"));
        AutomationProperties.SetName(showActions, "К образцу");
        var hint = Line("Проверка без отправки по сети", "Muted");
        hint.Margin = new Thickness(6, 0, 0, 0);
        var add = Label("Добавить подмену");
        quickAdd.Content = Row(new IconGlyph { Kind = "Add" }, add, new IconGlyph { Kind = "ChevronDown", Width = 12 });
        AutomationProperties.SetName(quickAdd, "Добавить подмену");
        var tabs = Columns("Auto,Auto,Auto,Auto,Auto,*,Auto,Auto,Auto", requestTab, responseTab, chooseSample,
            openSample, removeSample, hint, findField, showActions, quickAdd);
        tabs.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            chooseSample.MaxWidth = Math.Clamp(width - 760, 186, 360);
            hint.IsVisible = width >= 980;
            add.Text = width < 890 ? "Добавить" : "Добавить подмену";
        };
        return tabs;
    }
}
