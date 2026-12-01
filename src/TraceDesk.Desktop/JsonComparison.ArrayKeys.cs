using System.Text.Json;

namespace TraceDesk.Desktop;

internal sealed record JsonArrayLocation(string Path, int? LeftCount, int? RightCount);
internal sealed record JsonKeyCheck(int Missing, int Duplicates, int Common)
{
    public bool Unique => Missing == 0 && Duplicates == 0;
}

internal static partial class JsonComparison
{
    internal static IReadOnlyList<JsonArrayLocation> FindArrays(string left, string right, CancellationToken token)
    {
        var counts = new Dictionary<string, (int? Left, int? Right)>(StringComparer.Ordinal);
        VisitArrays(left, null, (path, array) => Add(path, array.GetArrayLength(), false), token);
        VisitArrays(right, null, (path, array) => Add(path, array.GetArrayLength(), true), token);
        return counts.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new JsonArrayLocation(pair.Key, pair.Value.Left, pair.Value.Right)).ToArray();

        void Add(string path, int size, bool rightSide)
        {
            var old = counts.GetValueOrDefault(path);
            counts[path] = rightSide ? (old.Left, (old.Right ?? 0) + size) : ((old.Left ?? 0) + size, old.Right);
        }
    }

    private static void VisitArrays(string json, string? target, Action<string, JsonElement> visit, CancellationToken token)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, ParseOptions); }
        catch (JsonException) { return; }
        using (doc) Walk(doc.RootElement, "$");

        void Walk(JsonElement node, string path)
        {
            token.ThrowIfCancellationRequested();
            if (target != null && target != path &&
                !target.StartsWith(path + ".", StringComparison.Ordinal) &&
                !target.StartsWith(path + "[", StringComparison.Ordinal)) return;
            if (node.ValueKind == JsonValueKind.Array)
            {
                if (target == null || target == path) visit(path, node);
                if (target == path) return;
                string itemPath = path + "[*]";
                foreach (var item in node.EnumerateArray())
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Walk(item, itemPath);
            }
            else if (node.ValueKind == JsonValueKind.Object)
                foreach (var property in node.EnumerateObject())
                    if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                        Walk(property.Value, MemberPath(path, property.Name));
        }
    }

    internal sealed class ArrayKeyAnalysis
    {
        private readonly List<KeyGroup> groups = [];
        private readonly Dictionary<string, int> values = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> coverage = new(StringComparer.Ordinal);
        internal int Items { get; private set; }
        internal IReadOnlyList<string> Fields { get; }
        internal IReadOnlyList<string> Suggestions { get; }
        internal int Present(string field) => coverage.GetValueOrDefault(field);

        private sealed record KeyGroup(bool Right, IReadOnlyList<Dictionary<string, int>> Rows);
        private sealed record Candidate(string[] Fields, JsonKeyCheck Check)
        {
            public string Expression => string.Join(" + ", Fields);
        }

        internal ArrayKeyAnalysis(string left, string right, string path, CancellationToken token)
        {
            VisitArrays(left, path, (_, array) => AddGroup(array, false, token), token);
            VisitArrays(right, path, (_, array) => AddGroup(array, true, token), token);
            Fields = coverage.Keys.OrderByDescending(IdentityField).ThenBy(field => field, StringComparer.Ordinal).ToArray();
            Suggestions = Suggest(token);
        }

        private void AddGroup(JsonElement array, bool right, CancellationToken token)
        {
            var group = new List<Dictionary<string, int>>(array.GetArrayLength());
            foreach (var item in array.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                var row = new Dictionary<string, int>(StringComparer.Ordinal);
                if (item.ValueKind == JsonValueKind.Object) Collect(item, "", row, token);
                foreach (string field in row.Keys) coverage[field] = coverage.GetValueOrDefault(field) + 1;
                group.Add(row);
            }
            Items += group.Count;
            groups.Add(new(right, group));
        }

        private void Collect(JsonElement obj, string prefix, Dictionary<string, int> row, CancellationToken token)
        {
            var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in obj.EnumerateObject()) properties[property.Name] = property.Value;
            foreach (var (name, value) in properties)
            {
                token.ThrowIfCancellationRequested();
                if (name.IndexOfAny(['.', '+', ',']) >= 0 || string.IsNullOrWhiteSpace(name) || name != name.Trim()) continue;
                string field = prefix + name;
                if (value.ValueKind == JsonValueKind.Object)
                    Collect(value, field + ".", row, token);
                else if (value.ValueKind != JsonValueKind.Array)
                {
                    string key = SortKey(value, token);
                    if (!values.TryGetValue(key, out int id)) values.Add(key, id = values.Count + 1);
                    row[field] = id;
                }
            }
        }

        private static int IdentityField(string field)
        {
            var name = field[(field.LastIndexOf('.') + 1)..].ToLowerInvariant();
            if (name is "id" or "ticker" or "symbol" or "seccode" or "classcode" or "key" or "uuid") return 3;
            if (name.EndsWith("id") || name.EndsWith("code") || name.EndsWith("key")) return 2;
            return name is "name" or "type" ? 1 : 0;
        }

        private IReadOnlyList<string> Suggest(CancellationToken token)
        {
            if (Items == 0) return [];
            var eligible = Fields.Where(field => Present(field) == Items).Take(24).ToArray();
            var samples = groups.Where(group => group.Rows.Count > 0).GroupBy(group => group.Right)
                .SelectMany(side => side.Take(4)).Select(group => group with
                {
                    Rows = Enumerable.Range(0, Math.Min(group.Rows.Count, 24))
                        .Select(i => group.Rows[i * group.Rows.Count / Math.Min(group.Rows.Count, 24)]).ToArray()
                }).ToArray();
            List<Candidate> promising = [];
            var beam = eligible.Select(field => new Candidate([field], Evaluate([field], samples, token))).ToArray();
            for (int length = 1; length <= 4 && beam.Length > 0; length++)
            {
                promising.AddRange(Rank(beam.Where(candidate => candidate.Check.Unique)).Take(12));
                if (length == 4) break;
                var combinations = new Dictionary<string, string[]>(StringComparer.Ordinal);
                foreach (var candidate in Rank(beam).Take(10))
                foreach (var field in eligible)
                {
                    if (candidate.Fields.Contains(field)) continue;
                    string[] fields = eligible.Where(name => name == field || candidate.Fields.Contains(name)).ToArray();
                    combinations.TryAdd(string.Join(" + ", fields), fields);
                }
                beam = combinations.Values.Select(fields => new Candidate(fields, Evaluate(fields, samples, token))).ToArray();
            }

            var verified = promising.Select(candidate => candidate with { Check = Check(candidate.Fields, token) })
                .Where(candidate => candidate.Check.Unique).ToArray();
            return Rank(verified.Where(candidate => !verified.Any(other => other.Fields.Length < candidate.Fields.Length &&
                  other.Check.Common >= candidate.Check.Common && other.Fields.All(candidate.Fields.Contains))))
                .Take(8).Select(candidate => candidate.Expression).ToArray();
        }

        private static IOrderedEnumerable<Candidate> Rank(IEnumerable<Candidate> items) => items
            .OrderBy(candidate => candidate.Check.Duplicates).ThenByDescending(candidate => candidate.Check.Common)
            .ThenBy(candidate => candidate.Fields.Length).ThenByDescending(candidate => candidate.Fields.Sum(IdentityField))
            .ThenBy(candidate => candidate.Expression, StringComparer.Ordinal);

        internal JsonKeyCheck Check(string[] fields, CancellationToken token) => Evaluate(fields, groups, token);

        private static JsonKeyCheck Evaluate(string[] fields, IReadOnlyList<KeyGroup> source, CancellationToken token)
        {
            HashSet<string> left = new(StringComparer.Ordinal), right = new(StringComparer.Ordinal);
            int missing = 0, duplicates = 0;
            var parts = new int[fields.Length];
            foreach (var group in source)
            {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in group.Rows)
                {
                    token.ThrowIfCancellationRequested();
                    int i = 0;
                    for (; i < fields.Length && row.TryGetValue(fields[i], out parts[i]); i++) { }
                    if (i != fields.Length) { missing++; continue; }
                    if (!keys.Add(string.Join(",", parts))) duplicates++;
                }
                (group.Right ? right : left).UnionWith(keys);
            }
            return new(missing, duplicates, left.Count(right.Contains));
        }
    }
}
