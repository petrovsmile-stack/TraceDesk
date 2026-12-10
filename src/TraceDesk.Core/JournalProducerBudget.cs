namespace TraceDesk.Core;

// Bound simultaneous producers before they allocate bodies or frame previews. Waiting
// at the write queue alone cannot bound the bytes retained by the calling async methods.
internal sealed class JournalProducerBudget(int capacity)
{
    private readonly SemaphoreSlim slots = new(capacity, capacity);

    internal async ValueTask<Lease> EnterAsync(CancellationToken token)
    {
        await slots.WaitAsync(token).ConfigureAwait(false);
        return new(slots);
    }

    internal readonly struct Lease(SemaphoreSlim? slot) : IDisposable
    {
        public void Dispose() => slot?.Release();
    }
}
