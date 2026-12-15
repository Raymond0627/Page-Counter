using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public class MonthlyScanAccumulatorTests
{
    [Fact]
    public void Snapshot_GroupsByMonth_SortsChronologically_AndPutsUnknownLast()
    {
        var accumulator = new MonthlyScanAccumulator();

        accumulator.Add(new DateTime(2026, 5, 7, 13, 18, 46, DateTimeKind.Local), 10, false);
        accumulator.Add(new DateTime(2026, 5, 11, 15, 26, 52, DateTimeKind.Local), 20, false);
        accumulator.Add(new DateTime(2026, 4, 2, 9, 0, 0, DateTimeKind.Local), 7, false);
        accumulator.Add(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Local), 5, false);
        accumulator.Add(null, 3, false);
        accumulator.Add(new DateTime(2026, 5, 20, 0, 0, 0, DateTimeKind.Local), 99, true);

        var rows = accumulator.Snapshot();

        Assert.Equal(4, rows.Count);
        Assert.Equal("April 2026", rows[0].Label);
        Assert.Equal(1, rows[0].Documents);
        Assert.Equal(7, rows[0].Pages);
        Assert.Equal("May 2026", rows[1].Label);
        Assert.Equal(3, rows[1].Documents);
        Assert.Equal(30, rows[1].Pages);
        Assert.Equal("June 2026", rows[2].Label);
        Assert.Equal(1, rows[2].Documents);
        Assert.Equal(5, rows[2].Pages);
        Assert.True(rows[3].IsUnknown);
        Assert.Equal("Unknown", rows[3].Label);
        Assert.Equal(1, rows[3].Documents);
        Assert.Equal(3, rows[3].Pages);
    }

    [Fact]
    public void Snapshot_ErrorDocumentCountsButDoesNotAddPages()
    {
        var accumulator = new MonthlyScanAccumulator();
        accumulator.Add(new DateTime(2026, 5, 7, 0, 0, 0, DateTimeKind.Local), 0, true);

        var row = Assert.Single(accumulator.Snapshot());

        Assert.Equal(1, row.Documents);
        Assert.Equal(0, row.Pages);
    }

    [Fact]
    public void Reset_ClearsAllMonthBuckets()
    {
        var accumulator = new MonthlyScanAccumulator();
        accumulator.Add(new DateTime(2026, 5, 7, 0, 0, 0, DateTimeKind.Local), 4, false);

        accumulator.Reset();

        Assert.Empty(accumulator.Snapshot());
    }
}
