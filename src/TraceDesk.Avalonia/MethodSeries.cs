using System.Collections.Immutable;
using System.Globalization;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

// Immutable snapshots let the worker update only the methods touched by the current journal batch.
internal sealed class MethodSeries
{
    private static readonly IComparer<Exchange> Chronological = Comparer<Exchange>.Create((a, b) =>
    {
        int time = a.Started.CompareTo(b.Started);
        return time != 0 ? time : a.Id.CompareTo(b.Id);
    });

    private readonly ImmutableList<Exchange> calls, errors;
    private readonly ImmutableList<long> intervals, durations;
    private readonly double totalDuration;
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    internal string Key { get; }
    internal string Verb => calls[0].Request.Method;
    internal string Address { get; }
    internal string Path { get; }
    internal string Name { get; }
    internal int Count => calls.Count;
    internal int ClientErrors { get; }
    internal int ServerErrors => errors.Count - ClientErrors;
    internal int Errors => errors.Count;
    internal IReadOnlyList<Exchange> Calls => calls;
    internal IReadOnlyList<Exchange> ErrorCalls => errors;
    internal double AverageDuration => durations.IsEmpty ? -1 : totalDuration / durations.Count;
    internal long P95 => durations.IsEmpty ? -1 : durations[durations.Count - 1 - durations.Count / 20];
    internal double? AverageInterval => Count == 1 ? null : (calls[^1].Started - calls[0].Started).TotalMilliseconds / (Count - 1);
    internal double? MinInterval => intervals.IsEmpty ? null : Milliseconds(intervals[0]);
    internal double? MaxInterval => intervals.IsEmpty ? null : Milliseconds(intervals[^1]);
    internal double? MedianInterval => intervals.IsEmpty ? null :
        (Milliseconds(intervals[(Count - 2) / 2]) + Milliseconds(intervals[(Count - 1) / 2])) / 2;

    private static double Milliseconds(long ticks) => (double)ticks / TimeSpan.TicksPerMillisecond;

    internal double? IntervalBefore(Exchange call)
    {
        int index = calls.BinarySearch(call, Chronological);
        return index <= 0 ? null : (call.Started - calls[index - 1].Started).TotalMilliseconds;
    }

    internal static string Time(double? ms) => ms switch
    {
        null or < 0 => "—",
        < 1000 => ms.Value.ToString("0.##", Russian) + " мс",
        _ => (ms.Value / 1000).ToString("0.##", Russian) + " с"
    };

    private MethodSeries(string key, IEnumerable<Exchange> added, MethodSeries? previous)
    {
        Key = key;
        var ordered = (previous?.calls ?? []).ToBuilder();
        var failures = (previous?.errors ?? []).ToBuilder();
        var gaps = (previous?.intervals ?? []).ToBuilder();
        var elapsed = (previous?.durations ?? []).ToBuilder();
        ClientErrors = previous?.ClientErrors ?? 0;
        totalDuration = previous?.totalDuration ?? 0;
        foreach (var row in added)
        {
            // Pinned rows, imports and requests completing out of order can split an existing interval.
            int position = ~ordered.BinarySearch(row, Chronological);
            if (position < 0) continue;
            if (position > 0 && position < ordered.Count)
                gaps.RemoveAt(gaps.BinarySearch((ordered[position].Started - ordered[position - 1].Started).Ticks));
            if (position > 0) Insert(gaps, (row.Started - ordered[position - 1].Started).Ticks);
            if (position < ordered.Count) Insert(gaps, (ordered[position].Started - row.Started).Ticks);
            ordered.Insert(position, row);
            if (row.DurationMs >= 0)
            {
                Insert(elapsed, row.DurationMs);
                totalDuration += row.DurationMs;
            }
            if (row.StatusClass is 4 or 5)
            {
                failures.Insert(~failures.BinarySearch(row, Chronological), row);
                if (row.StatusClass == 4) ClientErrors++;
            }
        }
        calls = ordered.ToImmutable();
        errors = failures.ToImmutable();
        intervals = gaps.ToImmutable();
        durations = elapsed.ToImmutable();
        var first = calls[0];
        Address = previous?.Address ?? AddressOf(first);
        Path = first.Path;
        Name = previous?.Name ?? NameOf(Path);

        static void Insert(ImmutableList<long>.Builder values, long value)
        {
            int i = values.BinarySearch(value);
            values.Insert(i < 0 ? ~i : i, value);
        }
    }

    internal static string AddressOf(Exchange row) => Uri.TryCreate(row.Request.Url, UriKind.Absolute, out var uri)
        ? uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + row.Path : row.Host + row.Path;

    // Keep the resource and operation together, including any trailing slash.
    internal static string NameOf(string path)
    {
        var trimmed = path.AsSpan().TrimEnd('/');
        int last = trimmed.LastIndexOf('/');
        int start = last > 0 ? trimmed[..last].LastIndexOf('/') : -1;
        return start > 0 ? path[start..] : path;
    }

    internal static MethodSeries[] Update(IReadOnlyList<MethodSeries> previous, IEnumerable<Exchange> added)
    {
        var groups = previous.ToDictionary(row => row.Key, StringComparer.Ordinal);
        var additions = added.Where(row => !row.IsTunnel && !row.IsTlsFailure)
            .ToLookup(row => row.EndpointKey, StringComparer.Ordinal);
        foreach (var group in additions)
            groups[group.Key] = new(group.Key, group, groups.GetValueOrDefault(group.Key));
        return groups.Values.ToArray();
    }
}
