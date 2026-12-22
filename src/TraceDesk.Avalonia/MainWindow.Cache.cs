using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private void OpenCacheEditor(CacheRule? current, Exchange? entry = null)
    {
        var rule = current ?? new CacheRule
        {
            Name = entry == null ? "Новое правило" : entry.Request.Method + " " + entry.Path,
            Method = entry?.Request.Method ?? "ANY",
            MatchKind = entry == null ? ToolRuleFields.NewMatchKind : "Exact",
            Pattern = entry?.Request.Url ?? ""
        };
        string key = entry == null ? "cache:" + rule.Id : "cache:exchange:" + entry.Id;
        if (ActivateWorkspace(key)) return;
        var fields = new ToolRuleFields(rule, rule.Pattern, rule.MatchKind,
            current == null ? "Новое правило отключения кэша" : "Редактирование правила отключения кэша");
        var status = Note();
        var editor = new Grid { Margin = new Thickness(12, 8, 12, 10), RowDefinitions = new("*,Auto"), RowSpacing = 8 };
        var options = new StackPanel { Spacing = 8, Children = { fields.View,
            Note("Правило действует в режиме «По правилам». Метод ANY включает GET и HEAD.") } };
        Add(editor, new ScrollViewer { Content = options }, 0);
        var close = Button(current == null ? "Отмена" : "Закрыть", () => CloseWorkspace(editor), icon: "Close");
        var save = Button("Сохранить", SaveRule, primary: true, icon: "Save");
        Add(editor, Footer(status, close, save), 1);
        var initial = fields.Draft;
        save.IsEnabled = entry != null;
        fields.Changed += () =>
        {
            save.IsEnabled = entry != null || fields.Draft != initial;
            status.Text = "";
        };
        editor.KeyDown += (_, e) =>
        {
            if (!IsSave(e)) return;
            e.Handled = true;
            if (save.IsEnabled) SaveRule();
        };
        AddWorkspace(editor, current == null ? "Новое правило отключения кэша" : "Кэш · " + rule.Name, key);

        void SaveRule()
        {
            try
            {
                var updated = new CacheRule { Id = rule.Id, Pattern = fields.Url, MatchKind = fields.MatchKind };
                fields.Apply(updated);
                var set = session.Rules.Read();
                var cache = set.CacheBypass;
                if (current == null)
                {
                    cache.Rules.Add(updated);
                    if (!cache.Enabled) cache.AllHosts = false;
                }
                else
                {
                    int index = cache.Rules.FindIndex(r => r.Id == rule.Id);
                    if (index < 0) throw new InvalidOperationException("Правило отключения кэша удалено.");
                    // Keep a change made in the list while this editor was open.
                    if (updated.Enabled == current.Enabled) updated.Enabled = cache.Rules[index].Enabled;
                    cache.Rules[index] = updated;
                }
                session.Rules.Save(set);
                CloseWorkspace(editor);
                OpenRuleList(RuleTool.Cache);
                RefreshRuleLists(RuleTool.Cache, updated.Id);
            }
            catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); }
        }
    }
}
