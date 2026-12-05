namespace ParquetNeo.Gui.Data;

/// <summary>Reads the values of one column of one row group into a <see cref="ColumnChunk"/>, from the stored values, with no objects made for them.</summary>
internal static class ChunkLoader
{
    /// <summary>How many entries are read at a time.</summary>
    private const int Batch = 32 * 1024;

    private delegate BatchRead BatchReader<T>(ColumnReader reader, Span<T> values, Span<int> definition, Span<int> repetition);

    /// <summary>Reads a column of a row group.</summary>
    /// <exception cref="OperationCanceledException">The token was cancelled while the column was read.</exception>
    public static ColumnChunk Load(ParquetFileReader file, int group, ColumnDescription column, CancellationToken cancellationToken)
    {
        var node = column.Node;
        if (node.MaxDefinitionLevel > byte.MaxValue)
        {
            return ColumnChunk.Failed("the column is nested too deeply to be shown");
        }

        using var reader = file.OpenRowGroup(group).OpenColumn(column.Index);
        long entryCount = reader.EntryCount;
        if (entryCount > int.MaxValue / 2)
        {
            return ColumnChunk.Failed($"the row group has {entryCount:N0} values in this column, more than the grid can hold");
        }

        var levels = new Levels((int)entryCount, column);
        return node.Type switch
        {
            PhysicalType.Boolean => ReadFixed<bool>(reader, levels, (r, v, d, p) => r.ReadBatch(v, d, p), values => new BooleanValues(values), cancellationToken),
            PhysicalType.Int32 => ReadFixed<int>(reader, levels, (r, v, d, p) => r.ReadBatch(v, d, p), values => new Int32Values(values, column.Format), cancellationToken),
            PhysicalType.Int64 => ReadFixed<long>(reader, levels, (r, v, d, p) => r.ReadBatch(v, d, p), values => new Int64Values(values, column.Format), cancellationToken),
            PhysicalType.Float => ReadFixed<float>(reader, levels, (r, v, d, p) => r.ReadBatch(v, d, p), values => new SingleValues(values), cancellationToken),
            PhysicalType.Double => ReadFixed<double>(reader, levels, (r, v, d, p) => r.ReadBatch(v, d, p), values => new DoubleValues(values), cancellationToken),
            PhysicalType.Int96 => ReadInt96(reader, levels, column, cancellationToken),
            PhysicalType.ByteArray => ReadByteArrays(reader, levels, column, cancellationToken),
            _ => ReadFixedBytes(reader, levels, column, cancellationToken),
        };
    }

    /// <summary>A column of numbers, or of booleans.</summary>
    private static ColumnChunk ReadFixed<T>(ColumnReader reader, Levels levels, BatchReader<T> read, Func<T[], IValueStore> make, CancellationToken cancellationToken)
    {
        var all = new T[levels.Entries];
        var batch = new T[Math.Min(Batch, Math.Max(1, levels.Entries))];
        for (int done = 0; done < levels.Entries;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int want = Math.Min(batch.Length, levels.Entries - done);
            var result = read(reader, batch.AsSpan(0, want), levels.DefinitionBuffer(want), levels.RepetitionBuffer(want));
            levels.Take(done, result, (entry, value) => all[entry] = batch[value]);
            done += result.Entries;
        }

        return levels.Finish(make(all));
    }

    private static ColumnChunk ReadInt96(ColumnReader reader, Levels levels, ColumnDescription column, CancellationToken cancellationToken)
    {
        var all = new long[levels.Entries];
        var batch = new DateTime[Math.Min(Batch, Math.Max(1, levels.Entries))];
        for (int done = 0; done < levels.Entries;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int want = Math.Min(batch.Length, levels.Entries - done);
            var result = reader.ReadBatch(batch.AsSpan(0, want), levels.DefinitionBuffer(want), levels.RepetitionBuffer(want));
            levels.Take(done, result, (entry, value) => all[entry] = batch[value].Ticks);
            done += result.Entries;
        }

        return levels.Finish(new Int64Values(all, column.Format));
    }

    /// <summary>A column of values of any length: they are copied one after the other into one array.</summary>
    private static ColumnChunk ReadByteArrays(ColumnReader reader, Levels levels, ColumnDescription column, CancellationToken cancellationToken)
    {
        var offsets = new int[levels.Entries + 1];
        var bytes = new GrowingBytes();
        var batch = new ReadOnlyMemory<byte>[Math.Min(Batch, Math.Max(1, levels.Entries))];
        for (int done = 0; done < levels.Entries;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int want = Math.Min(batch.Length, levels.Entries - done);
            var result = reader.ReadByteArrays(batch.AsSpan(0, want), levels.DefinitionBuffer(want), levels.RepetitionBuffer(want));

            // An entry that has no value is an empty one, so each entry starts where the one before it ended.
            int next = done;
            levels.Take(done, result, (entry, value) =>
            {
                for (; next < entry; next++)
                {
                    offsets[next + 1] = bytes.Length;
                }

                bytes.Append(batch[value].Span);
                offsets[entry + 1] = bytes.Length;
                next = entry + 1;
            });
            for (; next < done + result.Entries; next++)
            {
                offsets[next + 1] = bytes.Length;
            }

            done += result.Entries;
        }

        return levels.Finish(new ByteArrayValues(bytes.Buffer, offsets, column.Format));
    }

    private static ColumnChunk ReadFixedBytes(ColumnReader reader, Levels levels, ColumnDescription column, CancellationToken cancellationToken)
    {
        int width = column.Node.TypeLength ?? 1;
        if ((long)levels.Entries * width > int.MaxValue)
        {
            return ColumnChunk.Failed("the values of the row group are too large to be shown");
        }

        var all = new byte[levels.Entries * width];
        var batch = new byte[Math.Min(Batch, Math.Max(1, levels.Entries)) * width];
        for (int done = 0; done < levels.Entries;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int want = Math.Min(batch.Length / width, levels.Entries - done);
            var result = reader.ReadFixedLengthByteArrays(batch.AsSpan(0, want * width), levels.DefinitionBuffer(want), levels.RepetitionBuffer(want));
            levels.Take(done, result, (entry, value) => batch.AsSpan(value * width, width).CopyTo(all.AsSpan(entry * width, width)));
            done += result.Entries;
        }

        return levels.Finish(new FixedBytesValues(all, width, column.Format));
    }

    /// <summary>The definition and repetition levels of the entries of a column, as they are read, and what is made of them: which entries have a value, and where the rows start.</summary>
    private sealed class Levels
    {
        private readonly int _maxDefinition;
        private readonly int _definitionBeforeRepeated;
        private readonly int[]? _definitionBatch;
        private readonly int[]? _repetitionBatch;
        private readonly byte[]? _definition;
        private readonly List<int>? _rowStarts;

        public Levels(int entries, ColumnDescription column)
        {
            Entries = entries;
            _maxDefinition = column.Node.MaxDefinitionLevel;
            _definitionBeforeRepeated = column.DefinitionBeforeRepeated;
            int batch = Math.Min(Batch, Math.Max(1, entries));
            _definitionBatch = _maxDefinition > 0 ? new int[batch] : null;
            _repetitionBatch = column.Node.MaxRepetitionLevel > 0 ? new int[batch] : null;
            _definition = _maxDefinition > 0 ? new byte[entries] : null;
            _rowStarts = column.Node.MaxRepetitionLevel > 0 ? [] : null;
        }

        public int Entries { get; }

        public Span<int> DefinitionBuffer(int count) => _definitionBatch is null ? default : _definitionBatch.AsSpan(0, count);

        public Span<int> RepetitionBuffer(int count) => _repetitionBatch is null ? default : _repetitionBatch.AsSpan(0, count);

        /// <summary>
        /// Notes the entries a batch read, from the entry <paramref name="first"/>, and calls <paramref name="place"/> with the entry and the position
        /// among the values of the batch for each one that has a value (the values of a batch are only the ones that are not null).
        /// </summary>
        public void Take(int first, BatchRead result, Action<int, int> place)
        {
            if (result.Entries <= 0)
            {
                throw new InvalidDataException("the column ended before the number of values its row group says");
            }

            int value = 0;
            for (int i = 0; i < result.Entries; i++)
            {
                int entry = first + i;
                if (_repetitionBatch is not null && _repetitionBatch[i] == 0)
                {
                    _rowStarts!.Add(entry);
                }

                bool present = true;
                if (_definitionBatch is not null)
                {
                    _definition![entry] = (byte)_definitionBatch[i];
                    present = _definitionBatch[i] == _maxDefinition;
                }

                if (present)
                {
                    place(entry, value++);
                }
            }
        }

        public ColumnChunk Finish(IValueStore store)
        {
            if (_rowStarts is null)
            {
                return new ColumnChunk(store, _definition, null, Entries, _maxDefinition, _definitionBeforeRepeated);
            }

            int rows = _rowStarts.Count;
            _rowStarts.Add(Entries);
            return new ColumnChunk(store, _definition, _rowStarts.ToArray(), rows, _maxDefinition, _definitionBeforeRepeated);
        }
    }

    /// <summary>A byte array that grows as bytes are added, and is given whole at the end.</summary>
    private sealed class GrowingBytes
    {
        private byte[] _buffer = new byte[4096];
        private int _length;

        public int Length => _length;

        public byte[] Buffer => _length == _buffer.Length ? _buffer : _buffer.AsSpan(0, _length).ToArray();

        public void Append(ReadOnlySpan<byte> value)
        {
            long needed = (long)_length + value.Length;
            if (needed > int.MaxValue)
            {
                throw new InvalidDataException("the values of the row group are too large to be shown");
            }

            if (needed > _buffer.Length)
            {
                Array.Resize(ref _buffer, (int)Math.Min(int.MaxValue, Math.Max(needed, _buffer.Length * 2L)));
            }

            value.CopyTo(_buffer.AsSpan(_length));
            _length += value.Length;
        }
    }
}
