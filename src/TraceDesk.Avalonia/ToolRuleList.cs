using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal enum RuleTool { Breakpoints, Maps, Scripts, Delays, Cache }

internal sealed partial class ToolRuleList : UserControl
{
    private readonly RuleEngine engine;
    private readonly RuleTool kind;
    private static readonly DataFormat<string> ScriptIdFormat = DataFormat.CreateStringApplicationFormat("TraceDesk-ScriptId");

    internal static string Title(RuleTool kind) => kind switch
    {
        RuleTool.Cache => "Отключить кэш",
        RuleTool.Breakpoints => "Брейкпоинты", RuleTool.Maps => "Локальная подмена", RuleTool.Delays => "Задержка", _ => "Скрипты"
    };

    internal static bool ToolEnabled(RuleSet set, RuleTool kind) => kind switch
    {
        RuleTool.Cache => set.CacheBypass.Enabled,
        RuleTool.Breakpoints => set.BreakpointsEnabled, RuleTool.Maps => set.MapsEnabled, RuleTool.Delays => set.DelaysEnabled, _ => set.ScriptsEnabled
    };

    internal static void SetToolEnabled(RuleSet set, RuleTool kind, bool enabled)
    {
        switch (kind)
        {
            case RuleTool.Breakpoints: set.BreakpointsEnabled = enabled; break;
            case RuleTool.Maps: set.MapsEnabled = enabled; break;
            case RuleTool.Delays: set.DelaysEnabled = enabled; break;
            case RuleTool.Scripts: set.ScriptsEnabled = enabled; break;
            case RuleTool.Cache: set.CacheBypass.Enabled = enabled; break;
        }
    }

    internal static IEnumerable<Rule> Rules(RuleSet set, RuleTool kind) => kind switch
    {
        RuleTool.Cache => set.CacheBypass.Rules,
        RuleTool.Breakpoints => set.Breakpoints, RuleTool.Maps => set.Maps, RuleTool.Delays => set.Delays, _ => set.Scripts
    };

    private void SetEnabled(Rule row, bool enabled) => Save(set =>
    {
        var current = Rules(set, kind).FirstOrDefault(candidate => candidate.Id == row.Id)
            ?? throw new InvalidOperationException("Правило удалено из списка.");
        current.Enabled = enabled;
    }, row.Id);

    private void Remove(Rule row, string? next) => Save(set =>
    {
        switch (kind)
        {
            case RuleTool.Breakpoints: set.Breakpoints.RemoveAll(item => item.Id == row.Id); break;
            case RuleTool.Delays: set.Delays.RemoveAll(item => item.Id == row.Id); break;
            case RuleTool.Maps: set.Maps.RemoveAll(item => item.Id == row.Id); break;
            case RuleTool.Scripts: set.Scripts.RemoveAll(item => item.Id == row.Id); break;
            case RuleTool.Cache: set.CacheBypass.Rules.RemoveAll(item => item.Id == row.Id); break;
        }
    }, next);

    private void Duplicate(ScriptRule row)
    {
        string id = Guid.NewGuid().ToString("N");
        Save(set =>
        {
            var source = set.Scripts.FirstOrDefault(item => item.Id == row.Id)
                ?? throw new InvalidOperationException("Скрипт удалён из списка.");
            set.Scripts.Add(new ScriptRule
            {
                Id = id, Name = source.Name + " (копия)", Enabled = source.Enabled, Method = source.Method,
                Pattern = source.Pattern, MatchKind = source.MatchKind, Format = source.Format,
                ProxymanRequest = source.ProxymanRequest, ProxymanResponse = source.ProxymanResponse,
                RequestCode = source.RequestCode, ResponseCode = source.ResponseCode, ProxymanCode = source.ProxymanCode,
                BuilderVersion = source.BuilderVersion, RequestSteps = ScriptBuilderEditor.Copy(source.RequestSteps),
                ResponseSteps = ScriptBuilderEditor.Copy(source.ResponseSteps)
            });
        }, id);
    }

    private static ListBoxItem? RowAt(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();

    private void InstallScriptReorder()
    {
        Point start = default;
        string? dragged = null;
        string? localDrag = null;
        Rows.AddHandler(PointerPressedEvent, (_, e) =>
        {
            dragged = null;
            if (!e.GetCurrentPoint(Rows).Properties.IsLeftButtonPressed ||
                e.Source is Visual visual && visual.GetSelfAndVisualAncestors().Any(item => item is CheckBox)) return;
            start = e.GetPosition(Rows);
            dragged = (RowAt(e.Source)?.Content as ScriptRule)?.Id;
        }, RoutingStrategies.Tunnel);
        Rows.PointerReleased += (_, _) => dragged = null;
        Rows.PointerMoved += async (_, e) =>
        {
            var position = e.GetPosition(Rows);
            if (dragged == null || !e.GetCurrentPoint(Rows).Properties.IsLeftButtonPressed ||
                Math.Abs(position.X - start.X) + Math.Abs(position.Y - start.Y) < 8) return;
            localDrag = dragged;
            dragged = null;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(ScriptIdFormat, localDrag));
            try { await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move); }
            catch (Exception ex) when (IsEditableError(ex)) { ShowError(ex); }
            finally { localDrag = null; }
        };
        DragDrop.SetAllowDrop(Rows, true);
        DragDrop.AddDragOverHandler(Rows, (_, e) =>
        {
            e.DragEffects = localDrag != null && e.DataTransfer.Formats.Contains(ScriptIdFormat)
                ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        });
        DragDrop.AddDropHandler(Rows, (_, e) =>
        {
            if (localDrag is not { } id || !e.DataTransfer.Formats.Contains(ScriptIdFormat)) return;
            var target = (RowAt(e.Source)?.Content as ScriptRule)?.Id;
            MoveScript(id, target);
            e.Handled = true;
        });
    }

    private void MoveScript(string id, string? target)
    {
        if (target == id) return;
        Save(set =>
        {
            int from = set.Scripts.FindIndex(item => item.Id == id);
            int to = target == null ? set.Scripts.Count - 1 : set.Scripts.FindIndex(item => item.Id == target);
            if (from < 0 || to < 0 || from == to) return;
            var item = set.Scripts[from];
            set.Scripts.RemoveAt(from);
            set.Scripts.Insert(to, item);
        }, id);
    }

    private void ShowError(Exception ex)
    {
        Status.Text = ErrorText(ex);
        Status.IsVisible = true;
    }

    private void Save(Action<RuleSet> change, string? selected = null)
    {
        try
        {
            var set = engine.Read();
            change(set);
            engine.Save(set);
            Status.IsVisible = false;
        }
        catch (Exception ex) when (IsEditableError(ex)) { ShowError(ex); }
        Refresh(engine.Read(), selected);
    }
}
