using Pingra.Infrastructure.Persistence;

namespace Pingra.Integration.Tests.Persistence;

public sealed class UuidV7ValueGeneratorTests
{
    [Fact]
    public void Generated_ids_are_version_7()
    {
        Assert.Equal(7, UuidV7ValueGenerator.NewId().Version);
    }

    [Fact]
    public void Ids_from_later_timestamps_sort_after_earlier_ones()
    {
        var t0 = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var ids = Enumerable.Range(0, 100).Select(i => UuidV7ValueGenerator.NewId(t0.AddMilliseconds(i))).ToList();

        // UUIDv7 starts with a 48-bit big-endian millisecond timestamp, so the string form sorts by time.
        Assert.Equal(ids.Select(g => g.ToString()), ids.Select(g => g.ToString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Generator_produces_permanent_values()
    {
        Assert.False(new UuidV7ValueGenerator().GeneratesTemporaryValues);
    }
}
