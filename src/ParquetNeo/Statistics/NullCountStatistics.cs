using MetadataStatistics = ParquetNeo.Metadata.Statistics;

namespace ParquetNeo.Statistics;

/// <summary>For columns whose sort order is undefined or not supported yet: only the null count is recorded.</summary>
internal sealed class NullCountStatistics : StatisticsCollector
{
    public override MetadataStatistics Build(long nullCount) => new() { NullCount = nullCount };
}
