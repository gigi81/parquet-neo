using ParquetNeo.Compression;
using ParquetNeo.Compression.Lz4;
using ParquetNeo.Compression.Snappy;
using ParquetNeo.Compression.Zstd;

namespace ParquetNeo.Gui.Data;

/// <summary>What is in a cell that is asked for.</summary>
internal enum CellState
{
    /// <summary>The cell has a value, which is its text.</summary>
    Value,

    /// <summary>The cell is null.</summary>
    Null,

    /// <summary>The values of the cell are being read from the file.</summary>
    Loading,

    /// <summary>The values of the cell could not be read; the text says why.</summary>
    Error,

    /// <summary>There is no such cell.</summary>
    None,
}

/// <summary>A cell as text, and what that text is.</summary>
internal readonly record struct Cell(string? Text, CellState State);

/// <summary>
/// An opened Parquet file, for a grid to show. Opening reads the footer and nothing else: the columns, the row groups and the statistics
/// are known at once. A cell is read from the file when the grid asks for it (<see cref="Request"/>), by a few threads that each read
/// whole columns of a row group into compact arrays; those are kept in memory under a budget, and what is on the screen is never let go.
/// </summary>
internal sealed partial class ParquetDocument : IDisposable, IAsyncDisposable
{
    /// <summary>The bytes of chunks kept in memory when nothing says otherwise.</summary>
    public const long DefaultCacheBytes = 256L * 1024 * 1024;

    private const int MaxWorkers = 4;

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private static readonly ParquetReaderOptions ReaderOptions = new() { Codecs = new CodecRegistry().AddSnappy().AddZstd().AddLz4Raw() };

    private readonly ParquetFileReader _file;
    private readonly ChunkCache _cache;
    private readonly Dictionary<int, ColumnStats> _stats = [];
    private readonly HashSet<int> _statsStarted = [];
    private readonly HashSet<ChunkKey> _inFlight = [];
    private IReadOnlySet<ChunkKey> _wanted = new HashSet<ChunkKey>();
    private ChunkKey[] _order = [];
    private (int, int, int, int, int) _lastRequest = (-1, -1, -1, -1, 0);
    private int _workers;
    private int _readers; // the readers of the workers that are open (under _gate)
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously); // completed when the file has been let go of
    private bool _disposed;
    private bool _stopped; // the workers have been told to stop (under _gate): from then on the last reader to close lets go of the file

    private ParquetDocument(string path, ParquetFileReader file, long fileSize, long cacheBytes)
    {
        Path = path;
        _file = file;
        FileSize = fileSize;
        _cache = new ChunkCache(cacheBytes);
        Columns = file.Schema.Columns.Select(node => new ColumnDescription(node)).ToArray();
        GroupStarts = new long[file.RowGroupCount + 1];
        for (int group = 0; group < file.RowGroupCount; group++)
        {
            GroupStarts[group + 1] = GroupStarts[group] + file.Metadata.RowGroups[group].NumRows;
        }
    }

    /// <summary>Raised, on any thread, when something that the grid shows has changed: a chunk was read, or statistics were worked out.</summary>
    public event Action? Changed;

    public string Path { get; }

    public long FileSize { get; }

    /// <summary>The columns: the leaves of the schema.</summary>
    public IReadOnlyList<ColumnDescription> Columns { get; }

    /// <summary>Where each row group starts among the rows of the file, and the number of rows at the end.</summary>
    public long[] GroupStarts { get; }

    /// <summary>The rows of the file, whatever a filter lets through.</summary>
    public long TotalRows => GroupStarts[^1];

    /// <summary>The rows the grid shows: all of the file, or the ones that the filter lets through (so far, while it is scanning).</summary>
    public long RowCount => _rowOrder?.Length ?? _selection?.Count ?? TotalRows;

    public int RowGroupCount => _file.RowGroupCount;

    public string? CreatedBy => _file.Metadata.CreatedBy;

    public int FormatVersion => _file.Metadata.Version;

    /// <summary>The key and value pairs that the writer put in the file.</summary>
    public IReadOnlyList<(string Key, string? Value)> GetKeyValueMetadata() =>
        (_file.Metadata.KeyValueMetadata ?? []).Select(pair => (pair.Key, pair.Value)).ToArray();

    /// <summary>The bytes the chunks in memory take.</summary>
    public long CacheBytes => _cache.Bytes;

    /// <summary>The bytes the chunks in memory are kept under, unless they are on the screen.</summary>
    public long CacheBudget
    {
        get => _cache.Budget;
        set => _cache.Budget = value;
    }

    /// <summary>How many chunks are being read, or waiting to be.</summary>
    public int Loading
    {
        get
        {
            lock (_gate)
            {
                return _order.Count(key => !_cache.Contains(key));
            }
        }
    }

    /// <summary>Opens a file: reads its footer, and nothing of its data.</summary>
    public static ParquetDocument Open(string path, long cacheBytes = DefaultCacheBytes)
    {
        var info = new FileInfo(path);
        var file = OpenReader(path);
        try
        {
            return new ParquetDocument(path, file, info.Length, cacheBytes);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>The row group a row of the file is in.</summary>
    public int GroupOf(long row) => GroupOf(GroupStarts, row);

    /// <summary>Finds a row of the grid in the file: its row group, and its position in it.</summary>
    private bool Locate(long row, out int group, out int rowInGroup)
    {
        var selection = _selection;
        var order = _rowOrder;
        group = 0;
        rowInGroup = 0;
        if (order is not null)
        {
            if (row < 0 || row >= order.Length)
            {
                return false;
            }

            group = GroupOf(order[row]);
            rowInGroup = (int)(order[row] - GroupStarts[group]);
            return true;
        }

        if (selection is null)
        {
            if (row < 0 || row >= TotalRows)
            {
                return false;
            }

            group = GroupOf(row);
            rowInGroup = (int)(row - GroupStarts[group]);
            return true;
        }

        if (row < 0 || row >= selection.Count)
        {
            return false;
        }

        (group, rowInGroup) = selection.Locate(row);
        return true;
    }

    /// <summary>The row of the file (from 0) that is a row of the grid, or -1 when there is none.</summary>
    public long FileRow(long row) => Locate(row, out int group, out int rowInGroup) ? GroupStarts[group] + rowInGroup : -1;

    /// <summary>The row of the grid that shows a row of the file: the first one at or after it when a filter does not let it through.</summary>
    public long RowOfFileRow(long fileRow)
    {
        if (TotalRows == 0)
        {
            return 0;
        }

        fileRow = Math.Clamp(fileRow, 0, TotalRows - 1);
        var selection = _selection;
        if (_rowOrder is { } order)
        {
            return PositionOfFileRow(order, fileRow);
        }

        if (selection is null)
        {
            return fileRow;
        }

        int group = GroupOf(fileRow);
        return Math.Min(selection.FirstRowAtOrAfter(group, (int)(fileRow - GroupStarts[group])), Math.Max(0, selection.Count - 1));
    }

    /// <summary>The row group a row is in, from where each starts (and the number of rows at the end).</summary>
    internal static int GroupOf(long[] groupStarts, long row)
    {
        int index = Array.BinarySearch(groupStarts, row);
        if (index < 0)
        {
            return ~index - 1;
        }

        // Row groups with no rows start where the next one does: the row is in the last of them, which is the one that has it.
        while (index + 1 < groupStarts.Length && groupStarts[index + 1] == row)
        {
            index++;
        }

        return Math.Min(index, groupStarts.Length - 2);
    }

    /// <summary>The cell of a row and a column, as it is now: <see cref="CellState.Loading"/> when its values have still to be read.</summary>
    public Cell Cell(long row, int column)
    {
        if (column < 0 || column >= Columns.Count || !Locate(row, out int group, out int rowInGroup))
        {
            return new Cell(null, CellState.None);
        }

        if (!_cache.TryGet(new ChunkKey(group, column), out var chunk))
        {
            return new Cell(null, CellState.Loading);
        }

        string? text = chunk.Cell(rowInGroup);
        if (chunk.IsError)
        {
            return new Cell(text, CellState.Error);
        }

        return text is null ? new Cell(null, CellState.Null) : new Cell(text, CellState.Value);
    }

    /// <summary>The whole text of a cell (the cell is cut at some characters), or <c>null</c> when it is null or not read.</summary>
    public string? FullText(long row, int column)
    {
        return Locate(row, out int group, out int rowInGroup) && _cache.TryGet(new ChunkKey(group, column), out var chunk)
            ? chunk.Cell(rowInGroup, maxChars: 64 * 1024)
            : null;
    }

    /// <summary>
    /// Says which cells are on the screen, so that the chunks they are in are read (the ones that are not in memory) and kept. The chunks of the
    /// next row group in the direction of the scrolling are read after them, when there is room in the budget.
    /// </summary>
    /// <param name="firstRow">The first row on the screen.</param>
    /// <param name="lastRow">The last row on the screen.</param>
    /// <param name="firstColumn">The first column on the screen.</param>
    /// <param name="lastColumn">The last column on the screen.</param>
    /// <param name="direction">Which way the grid scrolled last: forward (positive) or back.</param>
    public void Request(long firstRow, long lastRow, int firstColumn, int lastColumn, int direction = 1)
    {
        long count = RowCount;
        if (count == 0 || Columns.Count == 0 || _disposed)
        {
            return;
        }

        var selection = _selection;
        var rowOrder = _rowOrder;
        firstRow = Math.Clamp(firstRow, 0, count - 1);
        lastRow = Math.Clamp(lastRow, firstRow, count - 1);
        firstColumn = Math.Clamp(firstColumn, 0, Columns.Count - 1);
        lastColumn = Math.Clamp(lastColumn, firstColumn, Columns.Count - 1);

        // The row groups the rows are in: the ones from the first row to the last when the rows are in the order of the file, and
        // whichever they are in when they are not.
        int firstGroup = 0;
        int lastGroup = 0;
        var groups = new SortedSet<int>();
        if (rowOrder is null)
        {
            if (!Locate(firstRow, out firstGroup, out _) || !Locate(lastRow, out lastGroup, out _))
            {
                return;
            }

            for (int group = firstGroup; group <= lastGroup; group++)
            {
                if (selection is null || selection.HitsIn(group) > 0)
                {
                    groups.Add(group);
                }
            }
        }
        else
        {
            for (long row = firstRow; row <= lastRow; row++)
            {
                groups.Add(GroupOf(rowOrder[row]));
            }
        }

        // The grid asks at every frame: what it asked for the last time is already being read or in memory.
        var request = rowOrder is null
            ? (firstGroup, lastGroup, firstColumn, lastColumn, Math.Sign(direction))
            : ((int)firstRow, (int)lastRow, firstColumn, lastColumn, Math.Sign(direction));
        if (request == _lastRequest)
        {
            return;
        }

        _lastRequest = request;

        var order = new List<ChunkKey>();
        var wanted = new HashSet<ChunkKey>();
        foreach (int group in groups)
        {
            for (int column = firstColumn; column <= lastColumn; column++)
            {
                var key = new ChunkKey(group, column);
                order.Add(key);
                wanted.Add(key);
                _cache.Touch(key);
            }
        }

        int step = direction >= 0 ? 1 : -1;
        int edge = direction >= 0 ? lastGroup : firstGroup;
        int ahead = selection is null ? edge + step : selection.NextGroupWithRows(edge, step);
        if (rowOrder is null && ahead >= 0 && ahead < RowGroupCount && _cache.Bytes < _cache.Budget / 2)
        {
            for (int column = firstColumn; column <= lastColumn; column++)
            {
                order.Add(new ChunkKey(ahead, column));
            }
        }

        lock (_gate)
        {
            _order = order.ToArray();
            _wanted = wanted;
            int pending = _order.Count(key => !_cache.Contains(key) && !_inFlight.Contains(key));
            for (; pending > 0 && _workers < MaxWorkers; pending--)
            {
                _workers++;
                _ = Task.Run(Work, _stop.Token);
            }
        }
    }

    /// <summary>The statistics of a column, from the footer; <c>null</c> while they are being worked out, which is started by the first call.</summary>
    public ColumnStats? StatsOf(int column)
    {
        lock (_gate)
        {
            if (_stats.TryGetValue(column, out var stats))
            {
                return stats;
            }

            if (!_statsStarted.Add(column))
            {
                return null;
            }
        }

        _ = Task.Run(() =>
        {
            ColumnStats stats;
            try
            {
                lock (_file)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    stats = ColumnStats.Compute(_file, Columns[column]);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                stats = ColumnStats.Unavailable;
            }

            lock (_gate)
            {
                _stats[column] = stats;
            }

            Changed?.Invoke();
        }, _stop.Token);
        return null;
    }

    /// <summary>Lets go of the file and waits until that is done, which is when the workers have closed their readers. A thread that must not wait uses <see cref="DisposeAsync"/>.</summary>
    public void Dispose() => DisposeAsync().AsTask().Wait(CancellationToken.None);

    /// <summary>
    /// Tells the workers to stop and returns at once: the task is complete when the file has been let go of (it can then be deleted or replaced, which Windows
    /// does not allow while it is open). Each worker has a reader of its own, with a handle on the file, and closes it soon after it has been told (the token is
    /// checked as a chunk is read); none opens another from now on. The last reader to close lets go of the file, so no thread waits for the workers.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return new ValueTask(_closed.Task);
            }

            _disposed = true;
            _order = [];
        }

        CancelScan();
        _stop.Cancel();

        bool release;
        lock (_gate)
        {
            // Either no reader is open now and this lets go of the file, or the last one that is open does (see ReaderClosed): never both, never none.
            _stopped = true;
            release = _readers == 0;
        }

        if (release)
        {
            _ = Task.Run(Release, CancellationToken.None); // not _stop.Token, which is cancelled: the file has to be let go of
        }

        return new ValueTask(_closed.Task);
    }

    private void Release()
    {
        try
        {
            lock (_file)
            {
                _file.Dispose();
            }

            _cache.Clear();
            _stop.Dispose();
        }
        finally
        {
            _closed.TrySetResult();
        }
    }

    /// <summary>Opens the file with a stream of its own, so that readers that work at the same time do not share a position.</summary>
    private static ParquetFileReader OpenReader(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 64 * 1024, FileOptions.RandomAccess);
        try
        {
            return ParquetFileReader.Open(stream, ReaderOptions);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>A reader for a worker, which closes it with <see cref="CloseReader"/>; none is opened once the document is disposed.</summary>
    internal ParquetFileReader OpenWorkerReader()
    {
        // Counted under the same lock that Dispose takes to say that it is disposed: a reader is either counted before (and let go of by the last to close) or refused.
        lock (_gate)
        {
            if (_disposed)
            {
                throw new OperationCanceledException();
            }

            _readers++;
        }

        try
        {
            return OpenReader(Path);
        }
        catch
        {
            ReaderClosed();
            throw;
        }
    }

    private void ReaderClosed()
    {
        bool release;
        lock (_gate)
        {
            release = --_readers == 0 && _stopped;
        }

        if (release)
        {
            Release();
        }
    }

    /// <summary>Closes the reader of a worker.</summary>
    private void CloseReader(ParquetFileReader? reader)
    {
        if (reader is not null)
        {
            reader.Dispose();
            ReaderClosed();
        }
    }

    /// <summary>A worker: reads the chunks that are wanted, one after the other, with a reader of its own, until there are none.</summary>
    private void Work()
    {
        ParquetFileReader? reader = null;
        try
        {
            while (true)
            {
                ChunkKey key;
                lock (_gate)
                {
                    var next = _order.Cast<ChunkKey?>().FirstOrDefault(candidate => !_cache.Contains(candidate!.Value) && !_inFlight.Contains(candidate.Value));
                    if (next is null || _disposed)
                    {
                        _workers--;
                        return;
                    }

                    key = next.Value;
                    _inFlight.Add(key);
                }

                ColumnChunk chunk;
                try
                {
                    reader ??= OpenWorkerReader();
                    chunk = ChunkLoader.Load(reader, key.Group, Columns[key.Column], _stop.Token);
                }
                catch (OperationCanceledException)
                {
                    chunk = ColumnChunk.Failed("cancelled");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    chunk = ColumnChunk.Failed(exception.Message);
                }

                IReadOnlySet<ChunkKey> wanted;
                lock (_gate)
                {
                    wanted = _wanted;
                    _inFlight.Remove(key);
                }

                if (!_disposed)
                {
                    _cache.Add(key, chunk, wanted);
                    Changed?.Invoke();
                }
            }
        }
        finally
        {
            CloseReader(reader);
        }
    }
}
