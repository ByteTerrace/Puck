using System.Globalization;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>The pacer's start arithmetic (spec/frame.md §6) with no GPU: Gpu.pace on a block a law fills, in virtual time.</summary>
public static class GpuPaceLaws {
    const long Ms = 1_000_000, Cycle = 16_668_000;

    /// <summary>What pace finds: the display, the last start and the newest first pixel, both from now, and the frames to skip.</summary>
    sealed record Case(string Name, ulong Cycle, ulong Interval, long Last, long? Anchor, uint Behind, long Most);

    /// <summary>
    /// However wrong a report, a clock or a count is, a frame waits for its start no longer than its display's cycles account
    /// for: two, and the starts it skips. A display whose cycle is no display's is taken to have said nothing.
    /// </summary>
    [Law("gpu/pace-bounds")]
    public static void Bounds() {
        const long Year = 365L * 86_400 * 1_000_000_000;
        Case[] cases = [
            new("a frame on time", Cycle, Cycle, -2 * Ms, 8 * Ms, 0, 2 * Cycle),
            new("no report yet", Cycle, Cycle, -2 * Ms, null, 0, 2 * Cycle),
            new("two starts to skip", Cycle, Cycle, -2 * Ms, 8 * Ms, 2, 4 * Cycle),
            new("more to skip than there are", Cycle, Cycle, -2 * Ms, 8 * Ms, 4_000_000_000, 10 * Cycle),
            new("a last start five seconds ahead", Cycle, Cycle, 5000 * Ms, 8 * Ms, 0, 2 * Cycle),
            new("a last start a year ahead", Cycle, Cycle, Year, null, 0, 2 * Cycle),
            new("a first pixel a year ahead", Cycle, Cycle, -2 * Ms, Year, 0, 2 * Cycle),
            new("a variable display", 6_944_000, ulong.MaxValue, -2 * Ms, null, 0, 2 * 7_244_000),
            new("a variable display, a last start five seconds ahead", 6_944_000, ulong.MaxValue, 5000 * Ms, null, 0, 2 * 7_244_000),
            new("a cycle of ten seconds", 10_000_000_000, 10_000_000_000, -2 * Ms, 8 * Ms, 0, 0),
            new("a cycle of a nanosecond", 1, 1, -2 * Ms, 8 * Ms, 0, 0),
            new("a variable cycle near 2^64", ulong.MaxValue - 5, ulong.MaxValue, -2 * Ms, null, 0, 0),
        ];
        string Numbers(Func<Case, ulong> of) => string.Join(", ", cases.Select(c => of(c).ToString(CultureInfo.InvariantCulture)));
        // The host's clock starts at a second; a moment before it wraps as the block's would.
        var source = $$"""
            module Paced
            import Gpu
            import Bytes
            const cycles: [u64; {{cases.Length}}] = ({{Numbers(c => c.Cycle)}})
            const intervals: [u64; {{cases.Length}}] = ({{Numbers(c => c.Interval)}})
            const lasts: [u64; {{cases.Length}}] = ({{Numbers(c => (ulong)c.Last)}})
            const anchors: [u64; {{cases.Length}}] = ({{Numbers(c => (ulong)(c.Anchor ?? 0))}})
            const skips: [u64; {{cases.Length}}] = ({{Numbers(c => c.Behind)}})
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              let gpu = host.reserve(2, 4194304)      // scratch, after code and gpu
              if gpu == null or host.commit(gpu, 65536) != 0 { return 0 }
              host.seal()
              for i in 0..{{cases.Length}} {
                Bytes.fill(gpu, 0, 65536)
                let now = host.now_ns()
                store(u64, gpu + 136, 1)
                store(u64, gpu + 30208, cycles[i])
                store(u64, gpu + 30216, intervals[i])
                store(u64, gpu + 30464, wrap(now + lasts[i]))
                store(u64, gpu + 30480, if anchors[i] == 0 then 0 else wrap(now + anchors[i]))
                store(u32, gpu + 30500, wrap(u32(skips[i])))
                let at = Gpu.pace(host, gpu)
                let line = stack(64)
                host.log(line, Bytes.decimal(line, wrap(host.now_ns() - now)))
                host.log(line, Bytes.decimal(line, if at > now then wrap(at - now) else 0))
              }
              return 0
            }

            """ + string.Concat(new[] { "Windows", "Linux" }.Select(os => $$"""
            node {{os}} {
              os {{os.ToLowerInvariant()}}
              rate 60
              worlds 1
              retiring 1
              entry Paced()
              Headless()
              budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
            }

            """));
        var node = new Session().Compile([.. MappedModules.Sources("src/gpu", "src/std").Append(Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "os", "os.puck")))
            .Append(Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "os", "headless.puck"))), new Source("paced.puck", source.ReplaceLineEndings("\n"))], true);
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        using var h = new NodeHost(node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux")), node.Products);
        h.Start(new Boot(BootReason.Fresh, 0, 1, default, default, Seq<BootWorld>.Empty));
        Assert.Equal(0u, h.Finish(), "the probe's end");
        Assert.Equal(cases.Length * 2, h.Log.Count, "a wait and a start for each case");
        var wrong = new List<string>();
        for (var i = 0; i < cases.Length; i++) {
            var (waited, start) = (long.Parse(h.Log[i * 2], CultureInfo.InvariantCulture), long.Parse(h.Log[(i * 2) + 1], CultureInfo.InvariantCulture));
            if (waited > cases[i].Most || start > cases[i].Most) {
                wrong.Add($"{cases[i].Name}: waited {waited / 1e6:F1} ms for a start {start / 1e6:F1} ms away, of {cases[i].Most / 1e6:F1} at most");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }
}
