using System.Diagnostics;

namespace ParquetNeo.Gui.Data;

/// <summary>How a scan for the rows that a filter lets through is going.</summary>
/// <param name="Active">Whether the row groups are still being scanned.</param>
/// <param name="GroupsDone">How many row groups have been scanned.</param>
/// <param name="Groups">How many there are.</param>
/// <param name="GroupsSkipped">How many were left out because their statistics say that no row of them holds the filter.</param>
/// <param name="Rows">How many rows the filter lets through so far.</param>
/// <param name="Error">Why the scan stopped, or <c>null</c>.</param>
internal readonly record struct FilterProgress(bool Active, int GroupsDone, int Groups, int GroupsSkipped, long Rows, string? Error);

internal sealed partial class ParquetDocument
{
    private volatile RowSelection? _selection;
    private FilterScan? _scan;

    /// <summary>Raised, on any thread, when the rows that the grid shows are other ones: a filter was set or removed, or a scan found more.</summary>
    public event Action? RowsChanged;

    /// <summary>Whether the rows shown are the ones that a filter lets through.</summary>
    public bool IsFiltered => _scan is not null;

    /// <summary>How the scan of the row groups for a filter is going.</summary>
    public FilterProgress Progress => _scan?.Progress() ?? default;

    /// <summary>
    /// Shows only the rows that hold a filter (or all of them, when it is <c>null</c> or has no condition that can be applied). The row groups
    /// are scanned in the background, up to a few at a time, and the rows are shown as the row groups, in order, are done; a row group whose
    /// statistics say that none of its rows can hold the filter is not read.
    /// </summary>
    public void SetFilter(RowFilter? filter)
    {
        var conditions = new List<CompiledCondition>();
        foreach (var condition in filter?.Conditions ?? [])
        {
            if (condition.TryCompile(filter!.MatchCase, out var compiled, out _) && compiled is not null)
            {
                conditions.Add(compiled);
            }
        }

        FilterScan? old;
        FilterScan? scan = null;
        SortJob? oldSort;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            // The order is of the rows that the filter let through: it is made again when the new filter is done.
            oldSort = _sortJob;
            _sortJob = null;
            _rowOrder = null;
            old = _scan;
            if (conditions.Count > 0)
            {
                scan = new FilterScan(this, conditions.ToArray(), filter!.MatchAll, RowGroupCount);
            }

            _scan = scan;
            _selection = scan is null ? null : new RowSelection([0], []);
            _lastRequest = (-1, -1, -1, -1, 0);
        }

        old?.Stop();
        oldSort?.Stop();
        RowsChanged?.Invoke();
        Changed?.Invoke();
        if (scan is null)
        {
            StartSort();
            return;
        }

        scan.Start(ScanWorker, Math.Min(MaxWorkers, Math.Max(1, RowGroupCount)));
    }

    private void CancelScan()
    {
        FilterScan? scan;
        lock (_gate)
        {
            scan = _scan;
            _scan = null;
        }

        scan?.Stop();
        SortJob? sort;
        lock (_gate)
        {
            sort = _sortJob;
            _sortJob = null;
        }

        sort?.Stop();
    }

    /// <summary>A worker of a scan: takes the next row group that nobody is scanning, until there are none.</summary>
    private void ScanWorker(FilterScan scan)
    {
        ParquetFileReader? reader = null;
        try
        {
            while (!scan.Token.IsCancellationRequested)
            {
                int group = scan.TakeGroup();
                if (group >= RowGroupCount)
                {
                    break;
                }

                reader ??= OpenWorkerReader();
                scan.Done(group, ScanGroup(reader, scan, group));
            }
        }
        catch (OperationCanceledException)
        {
            // The filter was changed: another scan is going.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            scan.Fail(exception.Message);
        }
        finally
        {
            CloseReader(reader);
            scan.WorkerEnded();
        }
    }

    /// <summary>The rows of a row group that hold the filter.</summary>
    private GroupHits ScanGroup(ParquetFileReader reader, FilterScan scan, int group)
    {
        long rowCount = reader.Metadata.RowGroups[group].NumRows;
        if (rowCount == 0)
        {
            return GroupHits.None;
        }

        if (rowCount > int.MaxValue / 2)
        {
            throw new InvalidDataException($"the row group {group} has {rowCount:N0} rows, more than can be filtered");
        }

        var groupReader = reader.OpenRowGroup(group);
        bool mayMatch = scan.MatchAll
            ? scan.Conditions.All(condition => condition.MayMatch(groupReader.GetStatistics(condition.Column.Index)))
            : scan.Conditions.Any(condition => condition.MayMatch(groupReader.GetStatistics(condition.Column.Index)));
        if (!mayMatch)
        {
            scan.Skipped();
            return GroupHits.None;
        }

        bool[]? combined = null;
        foreach (var condition in scan.Conditions)
        {
            scan.Token.ThrowIfCancellationRequested();
            if (combined is not null && (scan.MatchAll ? combined.AsSpan().IndexOf(true) < 0 : combined.AsSpan().IndexOf(false) < 0))
            {
                // The others cannot change the rows that hold it, or that do not.
                break;
            }

            var chunk = _cache.TryGet(new ChunkKey(group, condition.Column.Index), out var cached)
                ? cached
                : ChunkLoader.Load(reader, group, condition.Column, scan.Token);
            var matches = chunk.Match(condition);
            if (combined is null)
            {
                combined = matches;
                continue;
            }

            for (int row = 0; row < combined.Length; row++)
            {
                combined[row] = scan.MatchAll ? combined[row] && matches[row] : combined[row] || matches[row];
            }
        }

        return GroupHits.Of(combined!);
    }

    /// <summary>A scan: the conditions, the row groups that are done, and the rows found in the first ones.</summary>
    private sealed class FilterScan
    {
        private static readonly long PublishInterval = Stopwatch.Frequency / 10;

        private readonly ParquetDocument _document;
        private readonly Lock _lock = new();
        private readonly CancellationTokenSource _cancel = new();
        private readonly GroupHits?[] _results;
        private readonly List<long> _starts = [0];
        private readonly List<GroupHits> _hits = [];
        private int _next = -1;
        private int _done;
        private int _skipped;
        private int _published;
        private int _workers;
        private bool _disposed;
        private long _lastPublish;
        private string? _error;

        public FilterScan(ParquetDocument document, CompiledCondition[] conditions, bool matchAll, int groups)
        {
            _document = document;
            Conditions = conditions;
            MatchAll = matchAll;
            _results = new GroupHits?[groups];
        }

        public CompiledCondition[] Conditions { get; }

        public bool MatchAll { get; }

        public CancellationToken Token => _cancel.Token;

        public FilterProgress Progress()
        {
            lock (_lock)
            {
                bool active = _error is null && _done < _results.Length;
                return new FilterProgress(active, _done, _results.Length, _skipped, _starts[^1], _error);
            }
        }

        public void Start(Action<FilterScan> worker, int workers)
        {
            lock (_lock)
            {
                _workers = _results.Length == 0 ? 0 : workers;
                if (_workers == 0)
                {
                    DisposeLocked();
                    return;
                }
            }

            for (int i = 0; i < workers; i++)
            {
                _ = Task.Run(() => worker(this), CancellationToken.None);
            }
        }

        public int TakeGroup() => Interlocked.Increment(ref _next);

        public void Skipped() => Interlocked.Increment(ref _skipped);

        public void Stop()
        {
            lock (_lock)
            {
                if (!_disposed)
                {
                    _cancel.Cancel();
                }
            }
        }

        /// <summary>A worker is over: the last one lets go of the token.</summary>
        public void WorkerEnded()
        {
            lock (_lock)
            {
                if (--_workers <= 0)
                {
                    DisposeLocked();
                }
            }
        }

        private void DisposeLocked()
        {
            if (!_disposed)
            {
                _disposed = true;
                _cancel.Dispose();
            }
        }

        public void Fail(string error)
        {
            lock (_lock)
            {
                _error ??= error;
            }

            Stop();
            _document.RowsChanged?.Invoke();
            _document.Changed?.Invoke();
        }

        /// <summary>A row group was scanned: when the ones before it are too, the rows found are shown.</summary>
        public void Done(int group, GroupHits hits)
        {
            bool finished;
            lock (_lock)
            {
                _results[group] = hits;
                _done++;
                finished = _done == _results.Length;
                long now = Stopwatch.GetTimestamp();
                if (_done < _results.Length && now - _lastPublish < PublishInterval)
                {
                    return;
                }

                _lastPublish = now;
                while (_published < _results.Length && _results[_published] is { } ready)
                {
                    _starts.Add(_starts[^1] + ready.Count);
                    _hits.Add(ready);
                    _published++;
                }

                var selection = new RowSelection(_starts.ToArray(), _hits.ToArray());
                lock (_document._gate)
                {
                    if (!ReferenceEquals(_document._scan, this))
                    {
                        return;
                    }

                    _document._selection = selection;
                }
            }

            _document.RowsChanged?.Invoke();
            _document.Changed?.Invoke();
            if (finished)
            {
                _document.OnFilterScanned(this);
            }
        }
    }
}
