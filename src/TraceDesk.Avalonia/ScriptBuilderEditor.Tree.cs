using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    // The sample and the final packet describe the entire chain. "available" describes
    // the input to the selected change and is still used for editing its conditions.
    private sealed class TreeField(BuilderField field, TreeField? parent)
    {
        internal readonly TreeField? Parent = parent;
        internal readonly List<TreeField> Children = [];
        internal BuilderField? Original, Final;
        internal BuilderField Value => Original ?? Final!;
        internal readonly string Key = field.Target == BuilderTarget.Json
            ? field.Name[(parent?.Value.Name.Length ?? 0)..].TrimStart('.') : FieldLabel(field);
        internal int? Index;
        internal string Collection => Parent?.Value.Name ?? "";
        internal int Changes;
        internal bool Container => Children.Count != 0 || Value.ValueType is "Array" or "Object";
        internal bool Changed => Original?.ValueType != Final?.ValueType || Original?.Value != Final?.Value;
    }

    private sealed class TreeFields
    {
        internal readonly Dictionary<Address, TreeField> Fields = [];
        internal readonly Dictionary<BuilderTarget, List<TreeField>> Groups = [];
        internal readonly List<TreeField> Records = [];
    }

    private TreeFields? treeFields;
    private Snapshot? treeSample;
    private Stage? treeStage;
    private bool revealTree, naming;
    private readonly Dictionary<(bool Response, string Collection), List<string>> captions = [];
    private readonly Dictionary<string, string> recordLabels = [];
    private readonly HashSet<string> expandedRecords = [];

    private static TreeFields BuildTreeFields(IReadOnlyList<BuilderField> original,
        IReadOnlyList<BuilderField> final, CancellationToken token)
    {
        var result = new TreeFields();
        Merge(original, false);
        Merge(final, true);
        foreach (var group in result.Groups.Values)
            foreach (var root in group) CountChanges(root);
        return result;

        void Merge(IReadOnlyList<BuilderField> source, bool after)
        {
            // Fields() is in document order. Derive parents from depth, not punctuation
            // in the path, so e.g. ["a.b"] and ["field[1]"] stay single keys.
            var stack = new Stack<TreeField>();
            foreach (var field in source)
            {
                token.ThrowIfCancellationRequested();
                while (stack.Count > field.Depth) stack.Pop();
                var address = Address.Of(field);
                if (!result.Fields.TryGetValue(address, out var item))
                {
                    item = new(field, stack.TryPeek(out var parent) ? parent : null);
                    result.Fields.Add(address, item);
                    if (parent != null) parent.Children.Add(item);
                    else
                    {
                        if (!result.Groups.TryGetValue(field.Target, out var group))
                            result.Groups.Add(field.Target, group = []);
                        group.Add(item);
                    }
                    if (field.Target == BuilderTarget.Json && field.ValueType == "Object" &&
                        item.Key is ['[', .., ']'] && int.TryParse(item.Key.AsSpan(1, item.Key.Length - 2), out int index))
                    {
                        item.Index = index;
                        result.Records.Add(item);
                    }
                }
                if (after) item.Final = field;
                else item.Original = field;
                stack.Push(item);
            }
        }

        static int CountChanges(TreeField field)
        {
            int n = 0;
            foreach (var child in field.Children) n += CountChanges(child);
            return field.Changes = n == 0 && field.Changed ? 1 : n;
        }
    }

    private void RevealTreeSelection()
    {
        selectedField = null;
        revealTree = true;
        naming = false;
        search.Text = "";
    }

    private void SetTreeFields(TreeFields fields)
    {
        if (treeStage != current || treeSample != sample)
        {
            folded.Clear();
            expandedRecords.Clear();
            naming = false;
            treeStage = current;
            treeSample = sample;
            revealTree = true;
        }
        treeFields = fields;
        UpdateRecordLabels();
        if (!revealTree) return;
        revealTree = false;
        if (current.Active is not { } step) return;
        var match = draftSource != null && current.NewStep != null
            ? fields.Fields.GetValueOrDefault(Address.Of(draftSource))
            : fields.Fields.Values.FirstOrDefault(x => Matches(x.Value, step));
        if (match == null) return;
        selectedField = match.Value;
        if (match.Changes == 0) onlyChanges.IsChecked = false;
        RevealGroup(match.Value.Target);
        if (match.Value.Target != BuilderTarget.Json) return;
        expandedRecords.Clear();
        for (var parent = match.Parent; parent != null; parent = parent.Parent)
        {
            folded.Remove(parent.Value.Name);
            if (parent.Index.HasValue) expandedRecords.Add(parent.Value.Name);
        }
    }

    private int? TreeRecordIndex(string collection)
    {
        if (selectedField == null || treeFields == null || treeStage != current || treeSample != sample) return null;
        var entry = treeFields.Fields.GetValueOrDefault(Address.Of(selectedField));
        for (var item = entry; item != null; item = item.Parent)
            if (item.Index.HasValue && item.Collection == collection) return item.Index;
        return null;
    }

    private List<string> CaptionFields(string path)
    {
        if (captions.TryGetValue((IsResponse, path), out var keys)) return keys;
        if (display == null || !display.Tables.TryGetValue(path, out var table)) return [];
        // Prefer stable identifiers. Classification fields alone rarely identify a record.
        return table.Fields.Where(k => Priority(k) is 0 or 1 or 3).OrderBy(Priority).Take(2).ToList();
    }

    private void UpdateRecordLabels()
    {
        recordLabels.Clear();
        if (treeFields == null || display == null) return;
        foreach (var group in treeFields.Records.GroupBy(r => r.Collection))
        {
            if (!display.Tables.TryGetValue(group.Key, out var table)) continue;
            var keys = CaptionFields(group.Key);
            var used = new Dictionary<string, TreeField>();
            foreach (var record in group)
            {
                if (!table.Rows.TryGetValue(record.Index!.Value, out var row)) continue;
                var values = keys.Select(k => row.GetValueOrDefault(k))
                    .Select(c => c?.Original ?? c?.Final)
                    .Where(f => f != null && f.ValueType != "Null" && !string.IsNullOrWhiteSpace(f.Value));
                string text = string.Join(" · ", values.Select(f => Short(f!.Value, 50)));
                if (text.Length == 0) continue;
                if (!used.TryAdd(text, record))
                {
                    var first = used[text];
                    recordLabels[first.Value.Name] = text + " " + first.Key;
                    text += " " + record.Key;
                }
                recordLabels[record.Value.Name] = text;
            }
        }
    }

    private void ToggleCaption(ScriptBuilder.ArrayField member)
    {
        var keys = CaptionFields(member.Collection);
        if (!keys.Remove(member.Field)) keys.Add(member.Field);
        captions[(IsResponse, member.Collection)] = keys;
        UpdateRecordLabels();
        ShowFields();
    }
}
