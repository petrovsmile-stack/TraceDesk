using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

// An indexed balanced tree keeps insertion at the top and eviction at the end logarithmic.
internal sealed class JournalView : Collection<Exchange>, INotifyCollectionChanged
{
    internal static readonly IComparer<Exchange> Order = Comparer<Exchange>.Create((left, right) =>
    {
        int comparison = right.Pinned.CompareTo(left.Pinned);
        if (comparison == 0) comparison = right.Started.CompareTo(left.Started);
        return comparison == 0 ? right.Id.CompareTo(left.Id) : comparison;
    });
    private readonly ImmutableList<Exchange>.Builder tree;
    internal JournalView(IEnumerable<Exchange> sorted) : this(sorted.ToImmutableList().ToBuilder()) { }
    private JournalView(ImmutableList<Exchange>.Builder tree) : base(tree) => this.tree = tree;
    public event NotifyCollectionChangedEventHandler? CollectionChanged;
    internal ImmutableList<Exchange> Snapshot() => tree.ToImmutable();

    internal bool ContainsSorted(Exchange row) => tree.BinarySearch(row, Order) >= 0;
    internal void InsertSorted(Exchange row)
    {
        int index = tree.BinarySearch(row, Order);
        if (index >= 0) return;
        index = ~index;
        tree.Insert(index, row);
        CollectionChanged?.Invoke(this, new(NotifyCollectionChangedAction.Add, row, index));
    }
    internal void RemoveSorted(Exchange row)
    {
        int index = tree.BinarySearch(row, Order);
        if (index < 0) return;
        tree.RemoveAt(index);
        CollectionChanged?.Invoke(this, new(NotifyCollectionChangedAction.Remove, row, index));
    }
}
