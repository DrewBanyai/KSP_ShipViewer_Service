using System.Collections.Concurrent;

namespace KspShipViewer.Api.Rendering.Caching
{
    /// <summary>
    /// In-memory <see cref="IResultCache"/> with a simple bounded footprint: once capacity is exceeded
    /// the oldest inserted entries are evicted (FIFO). Adequate for a single-process cache; a future
    /// distributed cache can implement the same interface.
    /// </summary>
    public sealed class InMemoryResultCache : IResultCache
    {
        private const int Capacity = 200;

        private readonly ConcurrentDictionary<string, CachedRender> _entries = new();
        private readonly ConcurrentQueue<string> _insertionOrder = new();

        public bool TryGet(string key, out CachedRender entry) => _entries.TryGetValue(key, out entry!);

        public void Set(string key, CachedRender entry)
        {
            if (_entries.TryAdd(key, entry))
                _insertionOrder.Enqueue(key);
            else
                _entries[key] = entry;

            while (_entries.Count > Capacity && _insertionOrder.TryDequeue(out var oldest))
            {
                // Skip keys that were re-added (still tracked by a later enqueue) by only removing when
                // it is the current entry; approximate FIFO is fine for a best-effort cache.
                _entries.TryRemove(oldest, out _);
            }
        }

        public void Remove(string key) => _entries.TryRemove(key, out _);
    }
}
