# ParquetNeo

[![NuGet](https://img.shields.io/nuget/vpre/ParquetNeo.All?logo=nuget&label=ParquetNeo.All)](https://www.nuget.org/packages/ParquetNeo.All)
[![Downloads](https://img.shields.io/nuget/dt/ParquetNeo.All?logo=nuget)](https://www.nuget.org/packages/ParquetNeo.All)
[![Build](https://github.com/gigi81/parquet-neo/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/gigi81/parquet-neo/actions/workflows/ci.yml)
[![Coverage](https://codecov.io/gh/gigi81/parquet-neo/branch/main/graph/badge.svg)](https://codecov.io/gh/gigi81/parquet-neo)
[![Docs](https://img.shields.io/badge/docs-gigi81.github.io-blue)](https://gigi81.github.io/parquet-neo/)
[![License: MIT](https://img.shields.io/github/license/gigi81/parquet-neo)](LICENSE.md)
![.NET 10 | 11](https://img.shields.io/badge/.NET-10%20%7C%2011-512BD4?logo=dotnet)
![Native AOT](https://img.shields.io/badge/Native%20AOT-ready-brightgreen)

A high-performance .NET library for reading and writing [Apache Parquet](https://parquet.apache.org/) files.

> **Status:** early development: the API may still change before 1.0. See the [implementation plan](docs/PLAN.md).

**Documentation:** <https://gigi81.github.io/parquet-neo/> (articles and the API reference; the sources are in [`docs`](docs)).

## Installing

```bash
dotnet add package ParquetNeo.All
```

installs everything. To take less, install the packages you need (each brings the ones it depends on):

| Package | For |
|---|---|
| `ParquetNeo` | the low-level reader and writer, the ADO.NET reader and writer, filters |
| `ParquetNeo.Serialization` | `ParquetSerializer` for your classes and records, with the source generator for trimming and Native AOT |
| `ParquetNeo.Linq` | LINQ over files and directories (not trim or Native AOT safe) |
| `ParquetNeo.Compression.Snappy`, `.Lz4`, `.Zstd` | the codecs, one package each so that you only get the libraries you use |
| `ParquetNeo.Storage.S3`, `ParquetNeo.Storage.AzureBlobs` | reading files from Amazon S3 and from Azure Blob Storage, requesting only the byte ranges that are needed |
| `ParquetNeo.Extensions.DependencyInjection` | `AddParquetNeoMetrics()` and `AddParquetNeoTracing()`: the metrics (`System.Diagnostics.Metrics`) and the traces (`ActivitySource`) of ParquetNeo from the container |
| `ParquetNeo.OpenTelemetry` | `AddParquetNeoInstrumentation()`: subscribes an OpenTelemetry tracer provider and meter provider to ParquetNeo |
| `ParquetNeo.All` | all of the above, in one package |

And, not as a package, `src/ParquetNeo.Gui`: a [desktop viewer](docs/articles/gui.md) for Windows, macOS and Linux, which opens a file at once, shows the statistics of its columns at the top, reads rows as you scroll to them, and filters them by conditions on any column (skipping the row groups whose statistics rule them out) and sorts them, ascending or descending, by a click on a header. CI builds it for Windows (a zip to unzip and run, with nothing to install and no administrator rights), for Linux (a `.deb`, and a `.tar.gz` with an install script) and for macOS (`ParquetNeo.app` in a zip), and keeps them as downloads of each run.

## Goals

- **Fast:** span-based, allocation-conscious, SIMD where it pays off.
- **Two layers:**
  - a *low-level* API working on row groups and column chunks,
  - a *high-level* API that reads and writes plain DTOs.
- **Minimal dependencies:** the core depends only on the BCL.

## Writing a file

### High-level API

Each public property of a class or record becomes a column. Nested objects, lists and dictionaries work too.

```csharp
using ParquetNeo.Serialization;

var people = new List<Person>
{
    new(1, "Ada", new DateOnly(1815, 12, 10)),
    new(2, "Alan", new DateOnly(1912, 6, 23)),
    new(3, "Grace", new DateOnly(1906, 12, 9)),
};

using var file = File.Create("people.parquet");
ParquetSerializer.Serialize(people, file);

public record Person(int Id, string Name, DateOnly Born);
```

Read the rows back with `ParquetSerializer.Deserialize<Person>(stream)`.

#### Trimming and Native AOT

By default the serializer finds out how a type maps to columns by reflection and compiles that into code the first time the type
is used, which neither trimming nor Native AOT allows. Put `[ParquetSerializable]` on a type (or, for a type you do not own,
`[assembly: ParquetSerializable(typeof(TheirType))]`) and the source generator writes the mapping when you build, so nothing is
looked at or compiled at run time; the serializer is called as before. The generator handles properties that are single columns
(numbers, strings, dates, `Guid`, enums, byte arrays and their nullable forms), objects and structs (nested to any depth), and
arrays, lists, sets and dictionaries of any of them. A type created with a constructor without parameters is read with the
setters of its properties; one without, such as a record, is read by calling its constructor with the values of the properties it
names as parameters. For a type it cannot map (a property of a type that is not stored as columns, or no constructor that fits) it
reports a warning and the type keeps working through reflection; a type it can write but not read gets a warning of its own. In a
Native AOT program a type with no generated mapping is refused with an explanation.

#### Skipping row groups

Every row group records the smallest and largest value of each column, and how many are null. A filter checked against them skips the
row groups that cannot hold a row you want, which means they are not read (and with the asynchronous methods, not fetched):

```csharp
var recent = ParquetFilter.Column("Born").GreaterThanOrEqual(new DateOnly(1900, 1, 1)) & ParquetFilter.Column("Name").IsNotNull();
var rows = ParquetSerializer.Deserialize<Person>(stream, new ParquetDeserializerOptions { RowGroupFilter = recent });
```

A filter only prunes: the rows of the row groups that are read are all returned, so apply the condition to them as well when it
must hold exactly. `ParquetFileReader.GetMatchingRowGroups` and `ParquetDataReaderOptions.RowGroupFilter` take the same filter.

#### Checksums and bloom filters

Statistics rule out little when values are spread widely (ids, names). A bloom filter tells a reader that a value is certainly not
in a row group, so an equality filter skips it. Ask for one on the columns that are searched, and, if wanted, for the CRC-32 of every
page, which readers can verify:

```csharp
var written = new ParquetSerializerOptions
{
    Writer = new ParquetWriterOptions
    {
        WritePageChecksums = true,
        ColumnBloomFilters = new Dictionary<string, BloomFilterSettings> { ["Email"] = new() { FalsePositiveRate = 0.01 } },
    },
};
var found = ParquetSerializer.Deserialize<Person>(stream, new ParquetDeserializerOptions
{
    Reader = new ParquetReaderOptions { VerifyPageChecksums = true },       // a damaged page throws CorruptColumnException
    RowGroupFilter = ParquetFilter.Column("Email").Equal("ada@example.com"), // checked against the bloom filters too
});
```

Both are off by default because they cost time when writing: the checksums about a second per GB of page bytes, the bloom filters
(which hash and count every value of their columns) several times the time of writing those columns when the pages are not
compressed, and little when they are. Bloom filters in files written by other tools are read too (the layout follows the format specification); the asynchronous methods of
`ParquetSerializer` do not fetch them and check the statistics only.

#### Page index

A row group is made of many pages, and its statistics say nothing of which of them hold a value. A file written with a page index records where each page of a column starts and its smallest and largest value, so that a filter skips
pages as well as row groups, and only the pages that may hold a wanted row are read, decompressed and decoded:

```csharp
var options = new ParquetSerializerOptions { Writer = new ParquetWriterOptions { WritePageIndex = true } };
// ... Deserialize with a RowGroupFilter as above: the pages the filter rules out are not read either.
```

It pays when the values of a column are in some order (a time, an id that grows), which makes the bounds of a page tight. Reading 100
ids out of 2 million in one row group took 313 ms with the statistics of the row group only and 39 ms with the page index (158 and 48 ms
gzipped); the index took 2.5 KB of a 63 MB file, and writing took 8 to 10% longer, so it is off by default. A filter then returns the
rows of the pages it keeps, which still include rows it does not match. The low-level API has the same: `RowGroupReader.SelectRows(filter,
columns)` gives the rows to read, and `OpenColumn(index, selection)` reads only those. The asynchronous methods of `ParquetSerializer`
do not fetch the index.

#### LINQ over files

`ParquetNeo.Linq` queries a file, or all the files of a directory, with LINQ. A `Where` is turned into a filter that skips the files and
row groups whose statistics rule it out (the whole predicate is still applied to the rows that are read, so the result is exact), and a
query that ends in a `Select` reads only the columns it uses:

```csharp
using ParquetNeo.Linq;

var people = ParquetDataset.Open<Person>("people/");   // a file, or a directory (and the folders below it)
var names = people.Where(p => p.Born >= new DateOnly(1900, 1, 1) && p.Name != null)
                  .OrderBy(p => p.Born)
                  .Select(p => new { p.Name, p.Born })
                  .Take(100)
                  .ToList();

var plan = people.Where(p => p.Id > 5000).Explain();   // files and row groups skipped, columns read
int count = people.Count();                            // from the footers: no data is read
await foreach (var row in people.Where(p => p.Id > 5000).AsAsyncEnumerable()) { }
```

Every operator of LINQ to objects works on the rows that are read. Files are read in parallel, so without an `OrderBy` the rows
come in no particular order. The project builds expression trees and types at run time, so unlike the rest of the library it is not
safe with trimming or Native AOT.

### Low-level API

Describe the columns in a schema, then write one batch of values per column for each row group.

```csharp
using ParquetNeo;
using ParquetNeo.Schema;

var schema = new ParquetSchemaBuilder()
    .Int64("id")
    .String("name")
    .Build();

using var file = File.Create("people.parquet");
using var writer = ParquetFileWriter.Create(file, schema);
using (var group = writer.AppendRowGroup())
{
    group.NextColumn().WriteBatch([1L, 2L, 3L]);
    group.NextColumn().WriteStrings(["Ada", "Alan", "Grace"]);
}
```

With several columns, `WriteColumns` encodes them on different threads and makes the same file (it holds the encoded group in memory until all columns are done):

```csharp
using (var group = writer.AppendRowGroup())
{
    group.WriteColumns(
    [
        column => column.WriteBatch([1L, 2L, 3L]),
        column => column.WriteStrings(["Ada", "Alan", "Grace"]),
    ]);
}
```

`ParquetSchemaBuilder` describes a schema with a chain of calls (see [Low-level API](docs/articles/low-level.md#describing-the-schema) for nested types, and for making the nodes by hand when the builder does not have what you need). The footer is written when the writer is disposed. Read a column back with
`ParquetFileReader.Open(stream).OpenRowGroup(0).OpenColumn("id").ReadBatch(values)`.

## ADO.NET

Write the rows of any `IDataReader` (a database query, `DataTable.CreateDataReader()`, ...) as a Parquet file, and read a Parquet file as a `DbDataReader`, which works with `SqlBulkCopy`, `DataTable.Load` and the like.

```csharp
using ParquetNeo.Data;

using var query = command.ExecuteReader();
using var output = File.Create("orders.parquet");
ParquetDataWriter.Write(query, output);

using var input = File.OpenRead("orders.parquet");
using var reader = ParquetDataReader.Open(input);
while (reader.Read())
{
    Console.WriteLine($"{reader.GetInt64(0)} {reader.GetString(1)}");
}
```

## Repository layout

| Path | Contents |
|---|---|
| `src/ParquetNeo` | The core library: the file reader and writer, the schema, the encodings and codecs, and the ADO.NET reader and writer |
| `src/ParquetNeo.Serialization` | `ParquetSerializer`, which maps your classes and records to Parquet files, with the attributes that adjust it and the code the source generator writes against (add it to use the high-level API; it brings `ParquetNeo`) |
| `src/ParquetNeo.Linq` | `ParquetDataset<T>`: LINQ over a file or a directory of files, with skipping of files, row groups and columns (not trim or AOT safe) |
| `src/ParquetNeo.Generator` | The source generator behind `[ParquetSerializable]` (a Roslyn component, not a reference of your code) |
| `src/ParquetNeo.All` | The `ParquetNeo.All` package: no code, it depends on all the packages below |
| `src/ParquetNeo.Compression.Snappy`, `.Lz4`, `.Zstd` | The codecs, one package each |
| `src/ParquetNeo.Storage.S3`, `src/ParquetNeo.Storage.AzureBlobs` | Reading files from Amazon S3 and Azure Blob Storage (they implement `IParquetStorage` of `ParquetNeo`) |
| `src/ParquetNeo.Extensions.DependencyInjection` | `AddParquetNeoMetrics()` and `AddParquetNeoTracing()` for dependency injection |
| `src/ParquetNeo.OpenTelemetry` | `AddParquetNeoInstrumentation()` for OpenTelemetry |
| `src/ParquetNeo.Gui` | A cross-platform [Avalonia](https://avaloniaui.net/) viewer for Parquet files, on `ParquetNeo` and the codec packages: statistics of the columns from the footer, rows read on demand into a virtual grid, and filters by column conditions (an application, not a package) |
| `src/ParquetNeo.Enums` | The enumerations (the types of the Parquet format, and the options that name a choice), all in the `ParquetNeo` namespace |
| `tests/ParquetNeo.Tests` | Unit tests of `ParquetNeo` ([TUnit](https://tunit.dev/)) |
| `tests/ParquetNeo.Linq.Tests` | Unit tests of `ParquetNeo.Linq`: results against LINQ to objects, random predicates, plans, directories |
| `tests/ParquetNeo.Serialization.Tests` | Unit tests of `ParquetNeo.Serialization`, including the generated mappings against the reflection path |
| `tests/ParquetNeo.IntegrationTests` | ParquetNeo against pyarrow and DuckDB (files written by each are read by the other), and the S3 and Azure storages against real servers (SeaweedFS, moto, Azurite); each part is off unless its environment is set; its own workflow |
| `tests/ParquetNeo.AotSmoke` | A program published with Native AOT in CI: it uses the serializer with a generated mapping |
| `tests/ParquetNeo.Storage.S3.Tests`, `tests/ParquetNeo.Storage.AzureBlobs.Tests` | Unit tests of the storages against fakes of the AWS and Azure SDKs, and datasets and the serializer reading through them |
| `tests/ParquetNeo.Extensions.DependencyInjection.Tests`, `tests/ParquetNeo.OpenTelemetry.Tests` | Unit tests of the registration of the metrics and the tracing, and of the OpenTelemetry helpers against an in-memory exporter |
| `tests/ParquetNeo.Gui.Tests` | Tests of the viewer: values, chunks, statistics and cache with no screen, files of millions of rows, and the window drawn and used with Avalonia's headless platform |
| `tests/ParquetNeo.Enums.Tests`, `tests/ParquetNeo.Generator.Tests`, `tests/ParquetNeo.Compression.*.Tests` | Each project has a test project of its own; the add-on codec projects run the shared codec checks of `tests/ParquetNeo.Tests.Common` |
| `benchmarks/ParquetNeo.Benchmarks` | [BenchmarkDotNet](https://benchmarkdotnet.org/) benchmarks |
| `docs` | The documentation site ([docfx](https://dotnet.github.io/docfx/); `dotnet tool restore && dotnet docfx docs/docfx.json` builds it into `docs/_site`), the performance report and the plan |

The format is specified at [parquet.apache.org](https://parquet.apache.org/docs/file-format/), with the Thrift definitions in
[`parquet.thrift`](https://github.com/apache/parquet-format/blob/master/src/main/thrift/parquet.thrift).

## Building and testing

Requires the .NET 11 SDK (and the .NET 10 runtime to run the tests of the `net10.0` build). The packages support `net10.0` and `net11.0`. The version of the packages comes from the latest git tag `v1.2.3` (MinVer): push such a tag and the
`Publish` workflow tests, packs, checks the packages in a new Native AOT program and publishes them (nuget.org Trusted Publishing,
so no API key). `build/verify-packages.sh <folder> <version>` makes that check locally.

```bash
dotnet build -c Release
```

```bash
dotnet test -c Release
```

The integration tests against pyarrow (the Python implementation of Parquet: files written by one are read by the other) are skipped by
that command, which needs no Python; see [tests/ParquetNeo.IntegrationTests](tests/ParquetNeo.IntegrationTests/README.md) to run them. They run in the
`Integration tests` workflow.

## License

MIT — see [LICENSE.md](LICENSE.md).
