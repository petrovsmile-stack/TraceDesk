namespace TraceDesk.Core;

public static partial class ScriptBuilder
{
    private sealed partial class JavaScriptWriter
    {
        private string Pairs(BuilderTarget target, string message)
        {
            if (target == BuilderTarget.Header) return message + ".headers";
            helpers.Add(DecodePairs);
            if (target == BuilderTarget.Query)
            {
                helpers.Add(Query);
                return $"readQuery({message}.path)";
            }
            helpers.Add(Form);
            return $"readPairs({message}.body)";
        }

        private static string PairMatch(BuilderTarget target, string name) => target == BuilderTarget.Header
            ? $"pair.name.toLowerCase() === {Quote(name.ToLowerInvariant())}"
            : $"pair.name === {Quote(name)}";

        private void PairEdit(BuilderStep s)
        {
            bool header = s.Target == BuilderTarget.Header;
            if (s.Target == BuilderTarget.Form) Open("if (isForm(message))");
            string pairs = Pairs(s.Target, "message");
            Line($"const pairs = {pairs}" + (header ? ".map(h => ({ ...h }))" : "") + ";");
            Line($"const matches = pairs.filter(pair => {PairMatch(s.Target, s.Name)})" +
                (s.Occurrence == 0 ? "" : $".slice({s.Occurrence - 1}, {s.Occurrence})") + ";");
            Line("let changed = false;");
            if (s.Operation is BuilderOperation.Add or BuilderOperation.Upsert)
            {
                if (s.Operation == BuilderOperation.Upsert) Open("if (!matches.length)");
                Line("const current = matches[0]?.value;");
                When(s, () =>
                {
                    Line($"pairs.push({{ name: {Quote(s.Name)}, value: {Quote(s.Value)} }});");
                    Line("changed = true;");
                });
                if (s.Operation == BuilderOperation.Upsert) Close();
            }
            if (s.Operation != BuilderOperation.Add)
            {
                Open("for (const pair of matches)");
                Line("const current = pair.value;");
                When(s, () =>
                {
                    if (s.Operation == BuilderOperation.Remove) Line("pairs.splice(pairs.indexOf(pair), 1);");
                    else
                    {
                        var property = s.Operation == BuilderOperation.Rename ? "name" : "value";
                        Line($"const next = {Replacement(s)};");
                        Line($"if (pair.{property} === next) continue;");
                        Line($"pair.{property} = next;");
                        if (!header) Line("delete pair.raw;");
                    }
                    Line("changed = true;");
                });
                Close();
            }
            if (!header) helpers.Add(EncodePairs);
            switch (s.Target)
            {
                case BuilderTarget.Header: Line("if (changed) message.headers = pairs;"); break;
                case BuilderTarget.Query:
                    Open("if (changed)");
                    Line("const query = pairs.length ? '?' + encodePairs(pairs) : '';");
                    Line("message.path = message.path.split('?')[0] + query;");
                    Close();
                    break;
                case BuilderTarget.Form:
                    Line("if (changed) message.body = encodePairs(pairs);");
                    Close();
                    break;
            }
        }

        private const string Query = """
            function readQuery(path) {
              const start = path.indexOf('?');
              return start < 0 ? [] : readPairs(path.slice(start + 1));
            }
            """;

        private const string Form = """
            function isForm(msg) {
              return msg.headers.some(h => h.name.toLowerCase() === 'content-type' &&
                h.value.split(';')[0].trim().toLowerCase() === 'application/x-www-form-urlencoded');
            }
            """;

        private const string DecodePairs = """
            function readPairs(text) {
              function decode(s) {
                s = s.replace(/\+/g, ' ');
                try { return decodeURIComponent(s); } catch { return s; }
              }
              if (!text) return [];
              return text.split('&').map(raw => {
                const i = raw.indexOf('=');
                return { raw, name: decode(i < 0 ? raw : raw.slice(0, i)), value: i < 0 ? '' : decode(raw.slice(i + 1)) };
              });
            }
            """;

        private const string EncodePairs = """
            function encodePairs(pairs) {
              const encode = s => encodeURIComponent(s).replace(/%20/g, '+').replace(/~/g, '%7E').replace(/'/g, '%27');
              return pairs.map(p => p.raw ?? (encode(p.name) + '=' + encode(p.value))).join('&');
            }
            """;
    }
}
