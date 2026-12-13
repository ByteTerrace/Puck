using System.Diagnostics;
using System.Globalization;
using System.Text;
using Puck.Hosting;
using Xunit;

namespace Puck.Launcher.Tests;

// A benchmark's frames.csv row names every part of its iteration, so its parts sum to the iteration's work as run.json's
// do; a slow iteration's line names only the parts of NamedPartMilliseconds or more, which a sum of many small parts
// fell short of (91.5–96.2% of produce on the RTX 2060).
public sealed class HostFramePartsLawTests {
    [Fact]
    public void ARowsPartsSumToItsWorkWhereASlowLineNamesOnlyTheLargeOnes() {
        var parts = new HostFrameWorkTimes();
        var small = (long)(Stopwatch.Frequency * 0.0002);
        var large = (long)(Stopwatch.Frequency * 0.002);
        var whole = 0L;

        for (var part = 0; (part < (int)HostFrameWorkPart.Count); part++) {
            parts[part] = ((part == 0) ? large : small);
            whole += parts[part];
        }

        var row = new StringBuilder();
        var line = new StringBuilder();

        Assert.True(condition: HostFrameRecording.AppendNamedParts(builder: row, format: "0.###", least: 0, parts: in parts, separator: ";"));
        Assert.True(condition: HostFrameRecording.AppendNamedParts(builder: line, parts: in parts, separator: ", "));

        var named = row.ToString().Split(separator: ';');
        var sum = named.Sum(selector: static entry => double.Parse(s: entry[(entry.LastIndexOf(value: ' ') + 1)..], provider: CultureInfo.InvariantCulture));

        Assert.Equal(expected: (int)HostFrameWorkPart.Count, actual: named.Length);
        Assert.Equal(expected: HostFrameRecording.WorkMilliseconds(ticks: whole), actual: sum, tolerance: (0.0005 * named.Length));
        Assert.Single(collection: line.ToString().Split(separator: ", "));
    }
}
