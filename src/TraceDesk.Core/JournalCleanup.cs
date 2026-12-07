using System.Globalization;

namespace TraceDesk.Core;

public sealed record JournalCleanupPreview(long[] Ids, int PinnedCount)
{
    public static Task<JournalCleanupPreview> PrepareAsync(TraceSession session, DateTimeOffset? before,
        Func<Exchange, bool>? matches, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ids = new List<long>();
        int pinned = 0;
        foreach (var row in session.Snapshot())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (before is { } time && row.Started >= time || matches?.Invoke(row) == false) continue;
            ids.Add(row.Id);
            if (row.Pinned) pinned++;
        }
        return new JournalCleanupPreview(ids.ToArray(), pinned);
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
