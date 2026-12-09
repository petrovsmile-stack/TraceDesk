using System.Collections.ObjectModel;
using System.Collections.Specialized;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed class SocketFrameView() : Collection<SocketMessage>(new List<SocketMessage>()), INotifyCollectionChanged
{
    private readonly Queue<long> indices = new();
    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    internal void Update(long firstRetained, IEnumerable<(long Index, SocketMessage Message)> frames, bool replace)
    {
        int removed = 0;
        while (indices.TryPeek(out long oldest) && (replace || oldest < firstRetained))
        {
            indices.Dequeue();
            removed++;
        }

        var rows = (List<SocketMessage>)Items;
        rows.RemoveRange(0, removed);
        int firstAdded = rows.Count;
        foreach (var (index, message) in frames)
        {
            indices.Enqueue(index);
            rows.Add(message);
        }

        int added = rows.Count - firstAdded;
        if (removed == 0 && added == 0) return;
        // DataGridCollectionView processes individual item changes or a Reset.
        CollectionChanged?.Invoke(this, removed == 0 && added == 1
            ? new(NotifyCollectionChangedAction.Add, rows[firstAdded], firstAdded)
            : new(NotifyCollectionChangedAction.Reset));
    }
}
