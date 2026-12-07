using System.Numerics;

namespace ParquetNeo.Gui.Data;

/// <summary>A column to order the rows by, and which way.</summary>
internal readonly record struct SortSpec(int Column, bool Descending);

/// <summary>How the work of ordering the rows is going.</summary>
/// <param name="Active">Whether the rows are still being ordered (or wait for a filter to be done).</param>
/// <param name="Phase">What is being done: waiting for the filter, reading the column, or ordering.</param>
/// <param name="GroupsDone">How many row groups of the column have been read.</param>
/// <param name="Groups">How many have to be.</param>
/// <param name="Error">Why the rows could not be ordered, or <c>null</c>.</param>
internal readonly record struct SortProgress(bool Active, string Phase, int GroupsDone, int Groups, string? Error);

internal sealed partial class ParquetDocument
{
    private volatile int[]? _rowOrder;
    private SortSpec? _sort;
    private SortJob? _sortJob;

    /// <summary>The column the rows are ordered by (or are to be, when the order is not ready yet), or <c>null</c> for the order of the file.</summary>
    public SortSpec? Sort => _sort;

    /// <summary>How the work of ordering is going.</summary>
    public SortProgress SortProgress
    {
        get
        {
            var job = _sortJob;
            if (job is not null)
            {
                return job.Progress();
            }

            return _sort is not null && _rowOrder is null ? new SortProgress(true, "waiting for the filter", 0, 0, null) : default;
        }
    }

    /// <summary>
    /// Orders the rows by a column (or, with <c>null</c>, puts them back in the order of the file). The column is read whole, up to four row
    /// groups at a time, and what is kept is the place of each row (4 bytes); until the order is ready the rows are shown as they were. Rows
    /// with no value come last, whichever way the order goes, and rows that are equal stay in the order of the file. A column that is in a
    /// list cannot be ordered by.
    /// </summary>
    public void SetSort(SortSpec? sort)
    {
        if (sort is { } spec && (spec.Column < 0 || spec.Column >= Columns.Count || Columns[spec.Column].IsRepeated))
        {
            sort = null;
        }

        SortJob? old;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            old = _sortJob;
            _sortJob = null;
            _sort = sort;
            _rowOrder = null;
            _lastRequest = (-1, -1, -1, -1, 0);
        }

        old?.Stop();
        RowsChanged?.Invoke();
        Changed?.Invoke();
        StartSort();
    }

    /// <summary>Starts putting the rows in order, when there is an order to put them in and the rows that the filter lets through are known.</summary>
    private void StartSort()
    {
        var scan = _scan;
        if (scan is not null)
        {
            // The rows to order are the ones the filter lets through, which are not known until it is done: it comes back here then.
            var progress = scan.Progress();
            if (progress.Active || progress.Error is not null)
            {
                return;
            }
        }

        SortJob job;
        lock (_gate)
        {
            if (_disposed || _sort is not { } spec || _sortJob is not null)
            {
                return;
            }

            job = new SortJob(this, spec, scan is null ? null : _selection);
            _sortJob = job;
        }

        job.Start(Math.Min(MaxWorkers, Math.Max(1, RowGroupCount)));
    }

    /// <summary>A filter has found all its rows: when they are to be ordered, it is time.</summary>
    private void OnFilterScanned(FilterScan scan)
    {
        if (ReferenceEquals(_scan, scan))
        {
            StartSort();
        }
    }

    /// <summary>The position of a row of the file among the rows shown, or the one of the next row of the file that is shown.</summary>
    private static long PositionOfFileRow(int[] order, long fileRow)
    {
        long best = -1;
        long bestRow = long.MaxValue;
        for (int position = 0; position < order.Length; position++)
        {
            long row = order[position];
            if (row == fileRow)
            {
                return position;
            }

            if (row > fileRow && row < bestRow)
            {
                best = position;
                bestRow = row;
            }
        }

        return best >= 0 ? best : Math.Max(0, order.Length - 1);
    }

    /// <summary>The work of ordering the rows: reads the column of each row group, makes a key of each row, and puts the rows in order.</summary>
    private sealed class SortJob
    {
        private enum Keys
        {
            Whole,
            Fraction,
            Bytes,
        }

        private readonly ParquetDocument _document;
        private readonly RowSelection? _selection;
        private readonly CancellationTokenSource _cancel = new();
        private readonly Lock _lock = new();
        private readonly ColumnDescription _column;
        private readonly Keys _keys;
        private readonly int[] _groups;
        private readonly int[] _ids;
        private readonly bool[] _isNull;
        private readonly long[]? _wholeKeys;
        private readonly double[]? _fractionKeys;
        private readonly ulong[]? _prefixes;
        private readonly int[]? _groupOfRow;
        private readonly ColumnChunk?[]? _chunks;
        private int _next = -1;
        private int _done;
        private int _workers;
        private bool _disposed;
        private string _phase = "reading";
        private string? _error;

        public SortJob(ParquetDocument document, SortSpec spec, RowSelection? selection)
        {
            _document = document;
            _selection = selection;
            Spec = spec;
            _column = document.Columns[spec.Column];
            _keys = KeysOf(_column);
            long count = selection?.Count ?? document.TotalRows;
            if (count > int.MaxValue / 2)
            {
                _error = $"{count:N0} rows are more than can be put in order";
                _groups = [];
                _ids = [];
                _isNull = [];
                return;
            }

            int rows = (int)count;
            _ids = new int[rows];
            _isNull = new bool[rows];
            _groups = Enumerable.Range(0, document.RowGroupCount).Where(group => (selection?.HitsIn(group) ?? (int)Math.Min(int.MaxValue, document.GroupStarts[group + 1] - document.GroupStarts[group])) > 0).ToArray();
            _wholeKeys = _keys == Keys.Whole ? new long[rows] : null;
            _fractionKeys = _keys == Keys.Fraction ? new double[rows] : null;
            if (_keys == Keys.Bytes)
            {
                _prefixes = new ulong[rows];
                _groupOfRow = new int[rows];
                _chunks = new ColumnChunk?[document.RowGroupCount];
            }
        }

        public SortSpec Spec { get; }

        public SortProgress Progress()
        {
            lock (_lock)
            {
                return new SortProgress(_error is null && _result is null, _phase, _done, _groups.Length, _error);
            }
        }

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

        public void Start(int workers)
        {
            lock (_lock)
            {
                _workers = _error is null && _groups.Length > 0 ? workers : 0;
            }

            if (_error is not null)
            {
                _document.Changed?.Invoke();
                return;
            }

            if (_groups.Length == 0)
            {
                Finish();
                return;
            }

            for (int i = 0; i < workers; i++)
            {
                _ = Task.Run(Work, CancellationToken.None);
            }
        }

        /// <summary>How the values of a column are made into keys.</summary>
        private static Keys KeysOf(ColumnDescription column) => column.Node.Type switch
        {
            PhysicalType.Float or PhysicalType.Double => Keys.Fraction,
            PhysicalType.ByteArray => Keys.Bytes,
            PhysicalType.FixedLenByteArray => column.Format.Kind == ValueKind.Float16 ? Keys.Fraction : Keys.Bytes,
            _ => Keys.Whole,
        };

        private int[]? _result;

        private void Work()
        {
            ParquetFileReader? reader = null;
            try
            {
                while (!_cancel.Token.IsCancellationRequested)
                {
                    int slot = Interlocked.Increment(ref _next);
                    if (slot >= _groups.Length)
                    {
                        break;
                    }

                    int group = _groups[slot];
                    var chunk = _document._cache.TryGet(new ChunkKey(group, _column.Index), out var cached)
                        ? cached
                        : ChunkLoader.Load(reader ??= _document.OpenWorkerReader(), group, _column, _cancel.Token);
                    Fill(group, chunk);
                    lock (_lock)
                    {
                        _done++;
                    }

                    _document.Changed?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
                // The order was asked for again, or the filter changed: another job is going.
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Fail(exception.Message);
            }
            finally
            {
                _document.CloseReader(reader);
                bool last;
                lock (_lock)
                {
                    last = --_workers == 0 && _error is null && !_cancel.IsCancellationRequested && _done == _groups.Length;
                    if (_workers == 0 && !last)
                    {
                        DisposeLocked();
                    }
                }

                if (last)
                {
                    Finish();
                }
            }
        }

        private void Fail(string error)
        {
            lock (_lock)
            {
                _error ??= error;
                if (!_disposed)
                {
                    _cancel.Cancel();
                }
            }

            _document.RowsChanged?.Invoke();
            _document.Changed?.Invoke();
        }

        private void DisposeLocked()
        {
            if (!_disposed)
            {
                _disposed = true;
                _cancel.Dispose();
            }
        }

        /// <summary>All the row groups are read: puts the rows in order, and shows them so.</summary>
        private void Finish()
        {
            try
            {
                lock (_lock)
                {
                    _phase = "putting the rows in order";
                }

                _document.Changed?.Invoke();
                int[] positions = Order();
                var order = new int[positions.Length];
                for (int i = 0; i < positions.Length; i++)
                {
                    order[i] = _ids[positions[i]];
                }

                lock (_document._gate)
                {
                    if (!ReferenceEquals(_document._sortJob, this))
                    {
                        return;
                    }

                    _document._rowOrder = order;
                    _result = order;
                    _document._lastRequest = (-1, -1, -1, -1, 0);
                }

                _document.RowsChanged?.Invoke();
                _document.Changed?.Invoke();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Fail(exception.Message);
            }
            finally
            {
                lock (_lock)
                {
                    DisposeLocked();
                }
            }
        }

        private int[] Order() => _keys switch
        {
            Keys.Whole => RowSorter.ByLong(_wholeKeys!, _isNull, Spec.Descending),
            Keys.Fraction => RowSorter.ByDouble(_fractionKeys!, _isNull, Spec.Descending),
            _ => RowSorter.ByBytes(_prefixes!, _isNull, Spec.Descending, CompareBytes),
        };

        private int CompareBytes(int first, int second)
        {
            var a = BytesOf(first);
            var b = BytesOf(second);
            if (_column.Format.Kind == ValueKind.Decimal)
            {
                return new BigInteger(a, isUnsigned: false, isBigEndian: true).CompareTo(new BigInteger(b, isUnsigned: false, isBigEndian: true));
            }

            return Math.Sign(a.SequenceCompareTo(b));
        }

        private ReadOnlySpan<byte> BytesOf(int position)
        {
            int group = _groupOfRow![position];
            return ((IByteValues)_chunks![group]!.Store!).At((int)(_ids[position] - _document.GroupStarts[group]));
        }

        /// <summary>Makes the keys of the rows of a row group that are to be ordered.</summary>
        private void Fill(int group, ColumnChunk chunk)
        {
            if (chunk.Store is not { } store)
            {
                throw new InvalidDataException(chunk.Error);
            }

            long groupStart = _document.GroupStarts[group];
            var hits = _selection?.HitsOf(group) ?? GroupHits.All(chunk.Rows);
            int first = (int)(_selection?.StartOf(group) ?? groupStart);
            if (_chunks is not null)
            {
                _chunks[group] = chunk;
            }

            for (int k = 0; k < hits.Count; k++)
            {
                int row = hits.At(k);
                int position = first + k;
                _ids[position] = (int)(groupStart + row);
                if (_groupOfRow is not null)
                {
                    _groupOfRow[position] = group;
                }

                if (chunk.IsNullRow(row))
                {
                    _isNull[position] = true;
                    continue;
                }

                SetKey(store, row, position);
            }
        }

        private void SetKey(IValueStore store, int row, int position)
        {
            switch (store)
            {
                case Int32Values values:
                    _wholeKeys![position] = _column.Format.Kind == ValueKind.Unsigned ? (uint)values.Values[row] : values.Values[row];
                    break;
                case Int64Values values:
                    // An unsigned number is made one that is ordered as a signed one by turning its first bit over.
                    _wholeKeys![position] = _column.Format.Kind == ValueKind.Unsigned ? values.Values[row] ^ long.MinValue : values.Values[row];
                    break;
                case BooleanValues values:
                    _wholeKeys![position] = values.Values[row] ? 1 : 0;
                    break;
                case SingleValues values:
                    _fractionKeys![position] = values.Values[row];
                    break;
                case DoubleValues values:
                    _fractionKeys![position] = values.Values[row];
                    break;
                case IByteValues values when _keys == Keys.Fraction:
                    var half = values.At(row);
                    _fractionKeys![position] = half.Length == 2 ? (double)BitConverter.ToHalf(half) : double.NaN;
                    break;
                case IByteValues values:
                    _prefixes![position] = _column.Format.Kind == ValueKind.Decimal ? 0 : Prefix(values.At(row));
                    break;
                default:
                    throw new InvalidDataException("the values of this column cannot be put in order");
            }
        }

        /// <summary>The first 8 bytes of a value as a number, so that numbers are ordered as the bytes are.</summary>
        private static ulong Prefix(ReadOnlySpan<byte> value)
        {
            ulong prefix = 0;
            for (int i = 0; i < Math.Min(8, value.Length); i++)
            {
                prefix |= (ulong)value[i] << (56 - (8 * i));
            }

            return prefix;
        }
    }
}
