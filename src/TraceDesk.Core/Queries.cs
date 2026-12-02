using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Newtonsoft.Json.Linq;

namespace TraceDesk.Core;

public static class JsonQueries
{
    private const int OutputLimit = 4 * 1024 * 1024;

    public static async Task<string> RunAsync(string body, string mode, string expression,
        CancellationToken ct = default)
    {
        if (mode.Equals("JMESPath", StringComparison.OrdinalIgnoreCase))
            return await Task.Run(() => JsonTransform.Evaluate(body, expression), ct).ConfigureAwait(false);
        try { using var document = JsonDocument.Parse(body); }
        catch (JsonException e) { throw new FormatException("Тело содержит некорректный JSON: " + e.Message, e); }
        if (string.IsNullOrWhiteSpace(expression)) throw new FormatException("Введите выражение.");
        if (mode.Equals("jq", StringComparison.OrdinalIgnoreCase))
            return await RunJqAsync(body, expression, ct).ConfigureAwait(false);
        if (!mode.Equals("JSONPath", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Неизвестный режим запроса.");

        return await Task.Run(() =>
        {
            try
            {
                using var text = new StringReader(body);
                using var reader = new Newtonsoft.Json.JsonTextReader(text)
                    { DateParseHandling = Newtonsoft.Json.DateParseHandling.None };
                var data = JToken.ReadFrom(reader);
                var settings = new JsonSelectSettings { RegexMatchTimeout = TimeSpan.FromMilliseconds(250) };
                var values = new StringBuilder();
                foreach (var match in data.SelectTokens(expression, settings))
                {
                    ct.ThrowIfCancellationRequested();
                    values.AppendLine(match.ToString(Newtonsoft.Json.Formatting.None));
                    if (values.Length > OutputLimit) throw new InvalidOperationException("Результат превышает 4 МБ.");
                }
                return values.Length == 0 ? "Нет совпадений" : values.ToString().TrimEnd();
            }
            catch (Exception e) when (e is not OperationCanceledException && e is not InvalidOperationException)
            { throw new FormatException("Ошибка JSONPath: " + e.Message, e); }
        }, ct).ConfigureAwait(false);
    }

    private static async Task<string> RunJqAsync(string body, string expression, CancellationToken ct)
    {
        string command = OperatingSystem.IsWindows() ? "jq.exe" : "jq";
        string executable = Path.Combine(AppContext.BaseDirectory, command);
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo(File.Exists(executable) ? executable : command)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = utf8, StandardInputEncoding = utf8, StandardErrorEncoding = utf8
        };
        start.ArgumentList.Add("-Mc");
        start.ArgumentList.Add("(" + expression + "\n)");
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception e)
        { throw new InvalidOperationException($"Не удалось запустить {command}: {e.Message}", e); }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var registration = timeout.Token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        });
        async Task<string> Read(StreamReader stream)
        {
            var text = new StringBuilder();
            var buffer = new char[4096];
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false)) > 0)
            {
                text.Append(buffer, 0, count);
                if (text.Length > OutputLimit)
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    throw new InvalidOperationException("Результат jq превышает 4 МБ.");
                }
            }
            return text.ToString().TrimEnd();
        }
        async Task Write()
        {
            try { await process.StandardInput.WriteAsync(body.AsMemory(), timeout.Token).ConfigureAwait(false); }
            catch (IOException) { /* A syntax error may close stdin before the entire body is sent. */ }
            finally { try { process.StandardInput.Close(); } catch (IOException) { } }
        }
        try
        {
            var output = Read(process.StandardOutput);
            var error = Read(process.StandardError);
            await Task.WhenAll(output, error, Write(), process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new FormatException("Ошибка jq: " + await error.ConfigureAwait(false));
            var value = await output.ConfigureAwait(false);
            return value.Length == 0 ? "Нет совпадений" : value;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("Превышено время выполнения jq."); }
    }
}
