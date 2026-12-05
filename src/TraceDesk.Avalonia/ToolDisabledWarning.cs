using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class ToolDisabledWarning : DockPanel
{
    private readonly RuleEngine engine;
    private readonly RuleTool kind;
    private readonly Func<RuleSet, bool> hasEnabledRule;
    private readonly TextBlock message;
    private readonly string warning;

    internal ToolDisabledWarning(RuleEngine engine, RuleTool kind, Func<RuleSet, bool> hasEnabledRule)
    {
        this.engine = engine;
        this.kind = kind;
        this.hasEnabledRule = hasEnabledRule;
        warning = $"Инструмент «{ToolRuleList.Title(kind)}» выключен. Включённые правила не действуют.";
        message = Note();
        Message(message, warning, "Ink");
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        var enable = Button("Включить инструмент", Enable);
        enable.Margin = new Thickness(8, 0, 0, 0);
        enable.VerticalAlignment = VerticalAlignment.Center;
        SetDock(enable, Dock.Right);
        Children.Add(enable);
        Children.Add(message);
        AttachedToVisualTree += (_, _) => { engine.RulesChanged += RulesChanged; Refresh(); };
        DetachedFromVisualTree += (_, _) => engine.RulesChanged -= RulesChanged;
        Refresh();
    }

    internal void Refresh()
    {
        var set = engine.Read();
        IsVisible = !ToolRuleList.ToolEnabled(set, kind) && hasEnabledRule(set);
    }

    private void RulesChanged() => Dispatcher.UIThread.Post(Refresh);

    private void Enable()
    {
        Message(message, warning, "Ink");
        try
        {
            var set = engine.Read();
            if (!ToolRuleList.ToolEnabled(set, kind))
            {
                ToolRuleList.SetToolEnabled(set, kind, true);
                engine.Save(set);
            }
            Refresh();
        }
        catch (Exception ex) when (IsEditableError(ex)) { Message(message, ErrorText(ex), "Error"); }
    }
}
