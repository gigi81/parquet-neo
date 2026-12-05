using ParquetNeo.DataModel;
using ParquetNeo.Serialization;

namespace ParquetNeo.Gui.Tests;

/// <summary>A row with a column of most of the types a Parquet file has.</summary>
public sealed class Item
{
    public long Id { get; set; }

    public string? Name { get; set; }

    public double Score { get; set; }

    public float Ratio { get; set; }

    public bool Flag { get; set; }

    public int? Maybe { get; set; }

    public DateTime When { get; set; }

    public DateOnly Day { get; set; }

    public TimeOnly Clock { get; set; }

    public Guid Key { get; set; }

    public uint Unsigned { get; set; }

    public byte[]? Blob { get; set; }

    [ParquetDecimal(18, 4)]
    public decimal Price { get; set; }

    public List<int>? Tags { get; set; }

    public Address? Where { get; set; }
}

/// <summary>A group of columns.</summary>
public sealed class Address
{
    public string? City { get; set; }

    public int Zip { get; set; }
}

/// <summary>Files for the tests, written to a folder that goes away with the test.</summary>
public sealed class TempFolder : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("parquetneo-gui-").FullName;

    public string File(string name) => Path.Combine(_path, name);

    public void Dispose() => Directory.Delete(_path, recursive: true);

    /// <summary>Writes rows to a file, in row groups of <paramref name="rowGroupSize"/>.</summary>
    public string Write<T>(string name, IEnumerable<T> rows, int rowGroupSize = 100, CompressionCodec compression = CompressionCodec.Uncompressed, ParquetWriterOptions? writer = null)
    {
        string path = File(name);
        using var stream = System.IO.File.Create(path);
        ParquetSerializer.Serialize(rows, stream, new ParquetSerializerOptions
        {
            RowGroupSize = rowGroupSize,
            Writer = writer ?? new ParquetWriterOptions { Compression = compression },
        });
        return path;
    }

    /// <summary>A file with an INT96 timestamp (the deprecated one of Impala, Hive and older Spark), which ParquetNeo reads but cannot write: made by pyarrow.</summary>
    public string WriteInt96(string name)
    {
        string path = File(name);
        System.IO.File.WriteAllBytes(path, Convert.FromBase64String("UEFSMRUEFSAVIEwVCBUAEgAAAQAAAAIAAAADAAAABAAAABUAFRQVFCwVCBUQFQYVBhwAAAACAAAACAECA+QAFQQVSBVITBUGFQASAAAAylsHAAAAAOKEJQAAAAAAAAAAAIw9JQAAUjnb9ygAAMyTJQAVABUUFRQsFQgVEBUGFQYcAAAAAgAAAAMNAgMkABUEGTw1ABgGc2NoZW1hFQQAFQIlAhgCaWQAFQYlAhgGbGVnYWN5ABYIGRwZLCYAHBUCGTUABhAZGAJpZBUAFggWdhZ2JkQmCCksFQQVABUCABUAFRAVAgA8KQYZJgAIAAAAJgAcFQYZNQAGEBkYBmxlZ2FjeRUAFggWngEWngEm4gEmfiksFQQVABUCABUAFRAVAgA8KQYZJgIGAAAAFpQCFggmCBaUAgAZHBgMQVJST1c6c2NoZW1hGPgBLy8vLy83QUFBQUFRQUFBQUFBQUtBQXdBQmdBRkFBZ0FDZ0FBQUFBQkJBQU1BQUFBQ0FBSUFBQUFCQUFJQUFBQUJBQUFBQUlBQUFCTUFBQUFCQUFBQU16Ly8vOEFBQUVLRUFBQUFDQUFBQUFFQUFBQUFBQUFBQVlBQUFCc1pXZGhZM2tBQUFBQUJnQUlBQVlBQmdBQUFBQUFBZ0FRQUJRQUNBQUdBQWNBREFBQUFCQUFFQUFBQUFBQUFRSVFBQUFBSEFBQUFBUUFBQUFBQUFBQUFnQUFBR2xrQUFBSUFBd0FDQUFIQUFnQUFBQUFBQUFCSUFBQUFBPT0AGCBwYXJxdWV0LWNwcC1hcnJvdyB2ZXJzaW9uIDI2LjAuMRksHAAAHAAAAOABAABQQVIx"));
        return path;
    }

    /// <summary>The row of an item, so that a test knows what a cell should say.</summary>
    public static Item Make(int i) => new()
    {
        Id = i,
        Name = i % 7 == 0 ? null : $"name-{i}",
        Score = i / 4.0,
        Ratio = i / 8f,
        Flag = i % 2 == 0,
        Maybe = i % 5 == 0 ? null : i * 3,
        When = new DateTime(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc).AddSeconds(i),
        Day = new DateOnly(2020, 1, 1).AddDays(i),
        Clock = new TimeOnly(1, 2, 3).Add(TimeSpan.FromSeconds(i)),
        Key = new Guid(i, 0, 0, [1, 2, 3, 4, 5, 6, 7, 8]),
        Unsigned = uint.MaxValue - (uint)i,
        Blob = i % 3 == 0 ? [0xDE, 0xAD, 0xBE, 0xEF] : null,
        Price = i + 0.25m,
        Tags = i % 4 == 0 ? null : Enumerable.Range(0, i % 4).Select(t => (i * 10) + t).ToList(),
        Where = i % 6 == 0 ? null : new Address { City = $"city-{i % 10}", Zip = 10000 + i },
    };
}

/// <summary>A row with a map, and a list of objects.</summary>
public sealed class Nested
{
    public int Id { get; set; }

    public Dictionary<string, int>? Props { get; set; }

    public List<Address>? Places { get; set; }
}

/// <summary>A row with long lists, whose cells are cut.</summary>
public sealed class Wide
{
    public int Id { get; set; }

    public List<string> Words { get; set; } = [];
}

/// <summary>A row for the encodings that Parquet has besides PLAIN.</summary>
public sealed class Encoded
{
    public long Id { get; set; }

    public string Text { get; set; } = "";

    public string Word { get; set; } = "";

    public double Value { get; set; }
}

/// <summary>A row with a decimal that is stored as bytes (too many digits for a long), negative or not, or null.</summary>
public sealed class Money
{
    public int Id { get; set; }

    [ParquetDecimal(28, 4)]
    public decimal? Amount { get; set; }
}

/// <summary>A row with a half precision float, which is stored as two bytes.</summary>
public sealed class Halves
{
    public int Id { get; set; }

    public Half Value { get; set; }
}
