using System.Globalization;

namespace TraceDesk.Core;

public sealed record JournalCleanupPreview(long[] Ids, int PinnedCount)
{
    public bool IncludesEntireJournal { get; private init; }

    public static Task<JournalCleanupPreview> PrepareAsync(TraceSession session, DateTimeOffset? before,
        Func<Exchange, bool>? matches, CancellationToken cancellationToken) =>
        PrepareAsync(session, before, matches, outsideFilter: false, cancellationToken);

    public static Task<JournalCleanupPreview> PrepareOutsideFilterAsync(TraceSession session,
        Func<Exchange, bool> matches, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(matches);
        return PrepareAsync(session, null, matches, outsideFilter: true, cancellationToken);
    }

    private static Task<JournalCleanupPreview> PrepareAsync(TraceSession session, DateTimeOffset? before,
        Func<Exchange, bool>? matches, bool outsideFilter, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = session.Snapshot();
        var ids = new List<long>();
        int pinned = 0, available = snapshot.Length;
        foreach (var row in snapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (before is { } time && row.Started >= time) continue;
            bool matchesFilter;
            try { matchesFilter = matches?.Invoke(row) != false; }
            catch (JournalEntryExpiredException) { available--; continue; }
            if (matchesFilter == outsideFilter) continue;
            ids.Add(row.Id);
            if (row.Pinned) pinned++;
        }
        return new JournalCleanupPreview(ids.ToArray(), pinned)
        {
            IncludesEntireJournal = ids.Count > 0 && ids.Count == available
        };
    }, cancellationToken);

    public static bool TryParseLocalCutoff(string? date, string? time, out DateTimeOffset cutoff)
    {
        cutoff = default;
        string value = date?.Trim() + " " + time?.Trim();
        string[] formats = ["dd.MM.yyyy HH:mm", "dd.MM.yyyy HH:mm:ss"];
        if (!DateTime.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return false;
        return TryCreateLocalCutoff(local, out cutoff);
    }

    internal static bool TryCreateLocalCutoff(DateTime local, out DateTimeOffset cutoff)
    {
        cutoff = default;
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        var zone = TimeZoneInfo.Local;
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) return false;
        var offset = zone.GetUtcOffset(local);
        long utcTicks = local.Ticks - offset.Ticks;
        if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks) return false;
        cutoff = new(local, offset);
        return true;
    }
}
