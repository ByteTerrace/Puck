using System.Globalization;
using System.Text;

namespace Puck.Abstractions.Gpu;

/// <summary>
/// What a driver reports about one compiled compute pipeline: the figures that decide how many of its waves a GPU runs
/// at once, in one meaning on every driver, and every statistic the driver named, as it named them. A figure the driver
/// does not report is <see langword="null"/>, never derived from device constants the engine would have to keep per GPU
/// generation.
/// </summary>
/// <param name="SubgroupSize">The threads in one subgroup (wave or warp) of the executable.</param>
/// <param name="Registers">The vector registers each thread holds: the figure that bounds occupancy.</param>
/// <param name="WavesPerSimd">The waves of this pipeline one SIMD runs at once, as the driver computes it from every
/// resource the pipeline holds; <see langword="null"/> where the driver leaves occupancy to the reader.</param>
/// <param name="SpilledRegisters">The vector registers spilled to private memory, where the driver counts them apart.</param>
/// <param name="PrivateBytes">The private (scratch or local) memory each thread uses: spills and dynamically indexed
/// arrays.</param>
/// <param name="SharedBytes">The shared memory each workgroup holds.</param>
/// <param name="All">Every statistic the driver reported, by its own name, in its order.</param>
public sealed record GpuPipelineStatistics(
    int SubgroupSize,
    int? Registers,
    int? WavesPerSimd,
    int? SpilledRegisters,
    long? PrivateBytes,
    long? SharedBytes,
    IReadOnlyList<KeyValuePair<string, string>> All
) {
    /// <summary>Formats the figures the driver reported as <c>name=value</c> pairs, in a fixed order, leaving out each
    /// figure it did not report: <c>registers=168 waves=6 spilled=0 private=0 shared=16384 subgroup=64</c>.</summary>
    /// <returns>The pairs, separated by spaces.</returns>
    public string Summary() {
        var text = new StringBuilder();

        Append(text: text, name: "registers", value: Registers);
        Append(text: text, name: "waves", value: WavesPerSimd);
        Append(text: text, name: "spilled", value: SpilledRegisters);
        Append(text: text, name: "private", value: PrivateBytes);
        Append(text: text, name: "shared", value: SharedBytes);
        Append(text: text, name: "subgroup", value: SubgroupSize);

        return text.ToString();
    }

    private static void Append(StringBuilder text, string name, long? value) {
        if (value is not { } figure) {
            return;
        }

        text.Append(value: (text.Length == 0) ? string.Empty : " ")
            .Append(value: name)
            .Append(value: '=')
            .Append(value: figure.ToString(provider: CultureInfo.InvariantCulture));
    }
}
