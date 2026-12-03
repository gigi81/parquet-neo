namespace ParquetNeo.Gui.Data;

/// <summary>Which column of which row group.</summary>
internal readonly record struct ChunkKey(int Group, int Column);

/// <summary>
/// The chunks that are in memory, kept under a budget of bytes: when a chunk is added and the budget is passed, the ones that were used
/// least recently go, except the ones that are wanted now, which are what is on the screen.
/// </summary>
internal sealed class ChunkCache(long budgetBytes)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<ChunkKey, LinkedListNode<(ChunkKey Key, ColumnChunk Chunk)>> _entries = [];
    private readonly LinkedList<(ChunkKey Key, ColumnChunk Chunk)> _usage = new();
    private long _bytes;
    private long _budget = budgetBytes;

    /// <summary>The bytes the chunks take.</summary>
    public long Bytes
    {
        get
        {
            lock (_lock)
            {
                return _bytes;
            }
        }
    }

    /// <summary>The bytes the chunks are kept under, when they are not wanted.</summary>
    public long Budget
    {
        get
        {
            lock (_lock)
            {
                return _budget;
            }
        }

        set
        {
            lock (_lock)
            {
                _budget = Math.Max(0, value);
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>The chunk, if it is in memory. This does not count as a use: <see cref="Touch"/> does.</summary>
    public bool TryGet(ChunkKey key, out ColumnChunk chunk)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var node))
            {
                chunk = node.Value.Chunk;
                return true;
            }
        }

        chunk = null!;
        return false;
    }

    public bool Contains(ChunkKey key)
    {
        lock (_lock)
        {
            return _entries.ContainsKey(key);
        }
    }

    /// <summary>Notes that a chunk was used now, so that it is the last to go.</summary>
    public void Touch(ChunkKey key)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var node) && node != _usage.Last)
            {
                _usage.Remove(node);
                _usage.AddLast(node);
            }
        }
    }

    /// <summary>Adds a chunk, and lets go of the ones used least recently while the budget is passed, except the chunks of <paramref name="wanted"/>.</summary>
    public void Add(ChunkKey key, ColumnChunk chunk, IReadOnlySet<ChunkKey> wanted)
    {
        lock (_lock)
        {
            if (_entries.Remove(key, out var old))
            {
                _usage.Remove(old);
                _bytes -= old.Value.Chunk.SizeBytes;
            }

            _entries[key] = _usage.AddLast((key, chunk));
            _bytes += chunk.SizeBytes;
            for (var node = _usage.First; node is not null && _bytes > _budget;)
            {
                var next = node.Next;
                if (node.Value.Key != key && !wanted.Contains(node.Value.Key))
                {
                    _entries.Remove(node.Value.Key);
                    _usage.Remove(node);
                    _bytes -= node.Value.Chunk.SizeBytes;
                }

                node = next;
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _usage.Clear();
            _bytes = 0;
        }
    }
}
