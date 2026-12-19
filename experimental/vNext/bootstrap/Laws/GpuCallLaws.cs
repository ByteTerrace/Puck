using System.Globalization;
using System.Text;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// What the GPU modules ask of Vulkan, call for call and byte for byte, over the node's own window code (src/node/frames.puck) and a stand-in for
/// the driver (GpuStandIn.cs): opening, pacing, two frame programs switched while frames present, resizes, swapchains the driver calls
/// suboptimal or out of date, a view that is not the screen, and the end. The sessions are recorded in spec/vectors/calls: an edit that should
/// change nothing changes no line, and one that should shows a reviewer which calls it changed.
/// </summary>
public static unsafe partial class GpuCallLaws {
    internal static IEnumerable<Source> Sources() => MappedModules.Sources("src/gpu")
        .Concat(new[] { "src/std/bytes.puck", "src/std/presents.puck" }.Select(f => Files.Read(Paths.Root, Path.Combine(Paths.Root, f))));

    /// <param name="Frames">How many frames the session has.</param>
    /// <param name="Written">Whether the recording has its calls, or only their count and digest.</param>
    sealed record Session(string Name, string Shows, GpuStandIn.Machine Machine, int Frames, bool Written) {
        /// <summary>The window's size from a frame on.</summary>
        public IReadOnlyDictionary<int, (uint, uint)> Sizes { get; init; } = new Dictionary<int, (uint, uint)>();
        /// <summary>The frames at which the scene changes, so that its frame program is prepared beside the one drawn.</summary>
        public int[] Switches { get; init; } = [];
        /// <summary>Whether it ends with views that are not the screen, read back.</summary>
        public bool Views { get; init; }
    }

    static readonly Session[] Sessions = [
        new("timed", "every extension, on a display the system tells of", new() {
            Acquires = new Dictionary<int, int> { [27] = -1000001004, [31] = 2, [35] = 1000001003 }, Presents = new Dictionary<int, int> { [20] = 1000001003, [21] = 1000001003, [38] = -1000001004 },
        }, 52, true) { Sizes = new Dictionary<int, (uint, uint)> { [10] = (960, 540) }, Switches = [14, 44], Views = true },
        new("bare", "no optional extension, nothing known of the display, and swapchains retired by the timeline", new() { Cycle = 0, Optional = false, Statistics = false, AnySize = true, Images = 2, Formats = [43], Presents = new Dictionary<int, int> { [6] = -1000001004 } }, 14, true),
        new("waited", "nothing known of the display, so that the wait for the present before paces", new() { Cycle = 0 }, 340, false) { Sizes = new Dictionary<int, (uint, uint)> { [60] = (800, 450), [130] = (1024, 600) }, Switches = [40, 90, 200] },
        new("suboptimal", "a driver that calls each swapchain suboptimal until it is replaced", new() {
            Acquires = Enumerable.Range(100, 6).ToDictionary(i => i, _ => 1000001003), Presents = Enumerable.Range(100, 6).ToDictionary(i => i, _ => 1000001003),
        }, 340, false),
        new("variable", "a display whose cycle varies", new() { Varies = true }, 340, false) { Sizes = new Dictionary<int, (uint, uint)> { [150] = (1600, 900) } },
        new("fixed", "a fixed display over many frames and swapchains", new(), 640, false) {
            Sizes = new Dictionary<int, (uint, uint)> { [200] = (960, 540), [320] = (1280, 720), [400] = (640, 360) }, Switches = [64, 250],
        },
    ];

    /// <summary>The slice's frame program, and one whose first two passes draw a frame resource across a barrier, as the slice's shaders would.</summary>
    static (byte[] Slice, byte[] Resource, byte[][] Shaders) Programs() {
        var (vertex, fragment) = (SpirVLaws.Shader("shape", "draw_vertex"), SpirVLaws.Shader("shape", "draw_fragment"));
        var frame = Laws.Slice.Frame();
        var slice = frame with { Passes = frame.Passes.Select(p => p with { Vertex = Digest.Of(vertex), Fragment = Digest.Of(fragment) }).ToArray() };
        var constants = new ByteWriter();
        foreach (var x in new float[] { 0, 0, .5f, 0, 1, 0, 1, .5f, .5f, .5f, 0, 0, 1, 1 }) {
            constants.F32(x);
        }
        var start = (uint)slice.Constants.Length;
        PushSource[] From(uint at) => [new(PushSource.Constant, 0, 2, at, 0), new(PushSource.Constant, 8, 1, at + 8, 0), new(PushSource.Constant, 16, 4, at + 12, 0)];
        var draw = slice.Passes[0];
        var resource = slice with {
            Resources = new FrameResource[] {
                new(1, TexelFormat.Rgba8Unorm, 64, 48, 0, Usage.ColorTarget | Usage.CopySource | Usage.Sampled, 0), new(1, TexelFormat.Depth32Float, 64, 48, 0, Usage.DepthTarget, 1),
                new(2, 0, 0, 0, 4096, Usage.Storage, 2), new(1, TexelFormat.Rgba16Float, 32, 32, 0, Usage.ColorTarget | Usage.Storage, 0),
            },
            Passes = new FramePass[] {
                draw with { Target = 0, Clear = new float[] { 1, 0, 0, 1 }, Push = From(start) },
                draw with { Target = 0, Load = 1, Push = From(start + 28), Barriers = new FrameBarrier[] { new(0, Access.ColorWrite, Access.ColorWrite), new(1, Access.None, Access.DepthWrite), new(2, Access.StorageWrite, Access.StorageRead) } },
                draw with { Load = 2, Barriers = new FrameBarrier[] { new(0, Access.ColorWrite, Access.SampledRead), new(0, Access.SampledRead, Access.CopyRead), new(3, Access.CopyWrite, Access.StorageWrite) } },
            },
            Constants = [.. slice.Constants, .. constants.ToArray()],
        };
        return (slice.Encode(), resource.Encode(), [vertex, fragment]);
    }

    /// <summary>Runs a session, and gives what was called and said with the law's marks between.</summary>
    static GpuStandIn Run(Session session) {
        var s = new GpuStandIn(session.Machine);
        try {
            var (slice, resource, shaders) = Programs();
            foreach (var shader in shaders) {
                s.Serve(shader);
            }
            nint[] programs = [s.Serve(slice), s.Serve(resource)];
            var schema = s.Room(Plans.Slice.PresentSchema.Bytes);
            var area = s.Room((int)s.Call("Frames", "room"));
            var layout = new Layouts(GpuStandIn.Compiled, "Frames", "Area");
            var region = Region(s);
            s.Rung = () => s.Call("Frames", "swapchain", s.Table, area);
            void Size((uint Width, uint Height) size) {
                s.Window = size;
                *(ulong*)(area + layout["os"]) = ((ulong)size.Width << 32) | size.Height;
            }
            Size((1280, 720));
            (*(ulong*)(area + layout["os"] + 8), *(ulong*)(area + layout["os"] + 16)) = (session.Machine.Cycle, session.Machine.Varies ? 1UL : 0);
            s.Lines.Add("open");
            Assert.Equal(1L, s.Call("Frames", "open", s.Table, area, 0) & 1, "the window opens");
            var number = 1;
            for (var f = 1; f <= session.Frames; f++) {
                if (session.Written) {
                    s.Lines.Add($"frame {f}");
                }
                if (session.Sizes.TryGetValue(f, out var size)) {
                    Size(size);
                }
                if (session.Switches.Contains(f)) {
                    number++;
                }
                s.Apart(() => s.Call("Frames", "platform", s.Table, area, 0));
                Publish(region, (ulong)f);
                var origin = 1_000_000_000L - 16_666_667;
                s.Call("Frames", "frame", s.Table, area, number, region, schema, programs[(number - 1) % 2], 16, 60, origin);
                s.Clock += 300_000;                        // what the node does between
                s.Apart(() => s.Call("Frames", "swapchain", s.Table, area));
            }
            if (session.Views) {
                Views(s, area + layout["gpu.device"], area + layout["gpu.drawing"], area + layout["gpu.drawing.offscreen.view"], region);
            }
            s.Lines.Add("close");
            s.Call("Frames", "ended", area);
            s.Call("Frames", "ended", area);
            Assert.Equal(1L, s.Call("Frames", "finish", s.Table, area, 0, 2) & 1, "the window closes");
            return s;
        } catch {
            s.Dispose();
            throw;
        }
    }

    /// <summary>A present region (spec/layout.md §10) of two fixed, its slots' schema the slice's.</summary>
    static nint Region(GpuStandIn s) {
        var r = s.Room(64 + (3 * 128));
        for (var k = 0; k < 3; k++) {
            Plans.Slice.PresentSchema.Bytes.CopyTo(new Span<byte>((void*)(r + 64 + (128 * k) + 16), 32));
        }
        return r;
    }

    /// <summary>Publishes tick t: the place it moves from, and to.</summary>
    static void Publish(nint region, ulong t) {
        var slot = region + 64 + (128 * (nint)(t % 3));
        (*(ulong*)slot, *(ulong*)(slot + 8), *(uint*)(slot + 52)) = (t, t, t > 1 ? 1u : 0);
        (*(long*)(slot + 64), *(long*)(slot + 72)) = ((long)(t - 1) * 655, -(long)(t - 1) * 327);
        (*(long*)(slot + 80), *(long*)(slot + 88)) = ((long)t * 655, -(long)t * 327);
        *(ulong*)region = (t << 2) | (t % 3);
    }

    static void Views(GpuStandIn s, nint device, nint drawing, nint view, nint region) {
        s.Lines.Add("view");
        Assert.Equal(1L, s.Call("Drawing", "offscreen", device, drawing, 256, 128) & 1, "an offscreen target");
        s.Call("Drawing", "begin_view", device, drawing);
        Assert.Equal(0L, s.Call("Drawing", "execute", s.Table, device, drawing, view, 1, region, (40 << 16) + 32768), "the program with a resource is recorded");
        Assert.Equal(1L, s.Call("Drawing", "copy_resource", device, drawing, 1, 0, Access.CopyRead) & 1, "its resource is copied out");
        Assert.True(s.Call("Drawing", "end_view", device, drawing) != 0, "the pixels are mapped");
    }

    /// <summary>
    /// The recording: a line for each call the first time it is made just so, with a number, and the numbers alone where the same call comes again.
    /// </summary>
    static string Text(Session session, GpuStandIn s) {
        var t = new StringBuilder($"session {session.Name}: {session.Shows}\n");
        if (!session.Written) {
            var calls = s.Lines.Where(l => l.StartsWith("vk", StringComparison.Ordinal)).ToList();
            t.Append(CultureInfo.InvariantCulture, $"{calls.Count} calls, sha256 {Digest.Of(Encoding.UTF8.GetBytes(string.Join('\n', s.Lines)))}\n");
            foreach (var line in s.Lines.Where(l => l.StartsWith("log ", StringComparison.Ordinal))) {
                t.Append(line).Append('\n');
            }
            return t.ToString();
        }
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        var again = new List<int>();
        void Again() {
            if (again.Count > 0) {
                t.Append("again ").AppendJoin(' ', again).Append('\n');
                again.Clear();
            }
        }
        foreach (var line in s.Lines) {
            if (!line.StartsWith("vk", StringComparison.Ordinal)) {
                Again();
                t.Append(line).Append('\n');
            } else if (numbers.TryGetValue(line, out var n)) {
                again.Add(n);
            } else {
                Again();
                numbers.Add(line, numbers.Count + 1);
                t.Append(CultureInfo.InvariantCulture, $"{numbers.Count} {line}\n");
            }
        }
        Again();
        foreach (var who in s.Names.GroupBy(n => n.Split(' ')[0])) {
            t.Append($"asked of the {who.Key} by name: {string.Join(' ', who.Select(n => n.Split(' ')[1]))}\n");
        }
        return t.ToString();
    }

    public static string Directory => Path.Combine(Paths.Vectors, "calls");
    const string Header = """
        # What the engine asks of Vulkan in six sessions over a stand-in for the driver, call for call (src/gpu, src/node/frames.puck).
        # A call is written the first time it is made just so, with a number, and 'again' gives the numbers of those that come again.
        # {offset=word} gives each 32-bit word of a structure that is not zero, both in hexadecimal, and #n its size, so every byte
        # is here; offset: gives what a pointer points to. 'wait' is the frame thread's, in ns, and 'log' a line the node logs. A
        # session of hundreds of frames has the digest of all its lines. Law: gpu/calls; --write-vectors writes it.

        """;

    public static string Recorded() => Header + string.Concat(Sessions.Select(x => {
        using var s = Run(x);
        return "\n" + Text(x, s);
    }));

    /// <summary>The six sessions against spec/vectors/calls/sessions.txt, at the first line that differs.</summary>
    [Law("gpu/calls")]
    public static void Calls() {
        var (want, got) = (File.ReadAllText(Path.Combine(Directory, "sessions.txt")).ReplaceLineEndings("\n").Split('\n'), Recorded().Split('\n'));
        for (var i = 0; i < Math.Max(want.Length, got.Length); i++) {
            var (a, b) = (i < want.Length ? want[i] : "(the end)", i < got.Length ? got[i] : "(the end)");
            if (a != b) {
                var session = want.Take(i + 1).LastOrDefault(l => l.StartsWith("session ", StringComparison.Ordinal)) ?? "the header";
                var at = want.Take(i + 1).LastOrDefault(l => l.StartsWith("frame ", StringComparison.Ordinal) || l is "open" or "view" or "close");
                throw new LawFailure($"line {i + 1}, in {session.Split(':')[0]}, {at}: recorded '{a}', and now '{b}'; if the change is meant, write it with --write-vectors");
            }
        }
        Console.WriteLine($"calls: {want.Length} lines in {Sessions.Length} sessions");
    }

    /// <summary>
    /// The memory the GPU modules get is the compiler's to know: the node's Frames gives whole pages that hold its area, whose GPU block is as large as
    /// its modules' blocks are, and a block that grows makes the area grow with it and no one else's number wrong.
    /// </summary>
    [Law("gpu/block")]
    public static void Blocks() {
        var now = GpuStandIn.Compiled;
        var grown = new Compiler.Session().Compile([.. Sources().Concat(new[] { "src/os/os.puck", "src/os/headless.puck", "src/node/frames.puck" }
            .Select(f => Files.Read(Paths.Root, Path.Combine(Paths.Root, f))))
            .Select(s => s.Path.EndsWith("pacer.puck", StringComparison.Ordinal) ? new Source(s.Path, s.Text.Replace("  quiet: u32 ", "  more: [u64; 6336]\n  quiet: u32 ", StringComparison.Ordinal)) : s)], false);
        Assert.True(grown.Succeeded, string.Join("\n", grown.Diagnostics));
        var (area, more) = (new Layouts(now, "Frames", "Area"), new Layouts(grown, "Frames", "Area"));
        Assert.Equal(area.Size + (6336 * 8), more.Size, "the area grows by what a module's block did");
        foreach (var (c, layout) in new[] { (now, area), (grown, more) }) {
            using var frames = new MappedModules(c, c == now ? (OperatingSystem.IsWindows() ? "Win" : "Linux") : "Headless", "Frames");
            Assert.Equal((ulong)((layout.Size + 4095) / 4096 * 4096), frames.Call("Frames", "room"), "and Frames.room gives the pages that hold it");
        }
        var parts = new Layouts(now, "Gpu", "Block");
        Console.WriteLine($"gpu block: {parts.Size} bytes, of them {string.Join(", ", new[] { "device", "swapchains", "pacer", "drawing" }.Select(p => $"{p} {parts.SizeOf(p)}"))}; the node's area {area.Size}");
    }

    /// <summary>
    /// A pipeline that the driver says spills is refused each time it is asked for (FRM02, spec/frame.md §2): the same frame program asked for again,
    /// as an edit undone and made again does, is refused as it was the first time, and nothing of it is ever drawn.
    /// </summary>
    [Law("gpu/spills-twice")]
    public static void SpillsTwice() {
        using var s = new GpuStandIn(new GpuStandIn.Machine { Spills = 12 });
        var (slice, _, shaders) = Programs();
        foreach (var shader in shaders) {
            s.Serve(shader);
        }
        var (program, schema, region, area) = (s.Serve(slice), s.Room(Plans.Slice.PresentSchema.Bytes), Region(s), s.Room((int)s.Call("Frames", "room")));
        *(ulong*)(area + new Layouts(GpuStandIn.Compiled, "Frames", "Area")["os"]) = (1280UL << 32) | 720;
        Publish(region, 1);
        Assert.Equal(1L, s.Call("Frames", "open", s.Table, area, 0) & 1, "the window opens");
        int Refusals() => s.Lines.Count(l => l.StartsWith("log FRM02: pipeline 0 on Stand-in GPU reports Spilled VGPRs = 12: ", StringComparison.Ordinal));
        var before = 0;
        for (var scene = 1; scene <= 3; scene++) {
            for (var f = 0; f < 6; f++) {
                Assert.Equal(0L, s.Call("Frames", "frame", s.Table, area, scene, region, schema, program, 16, 60, 0), $"scene {scene} is not drawn");
                s.Apart(() => s.Call("Frames", "swapchain", s.Table, area));
            }
            Assert.True(Refusals() > before, $"scene {scene}'s frame program is refused, and the log says why");
            before = Refusals();
        }
        Assert.True(!s.Lines.Any(l => l.StartsWith("vkCmdDraw", StringComparison.Ordinal)), "nothing is drawn with a pipeline that spills");
        var (made, gone) = (s.Lines.Count(l => l.StartsWith("vkCreateGraphicsPipelines", StringComparison.Ordinal)), s.Lines.Count(l => l.StartsWith("vkDestroyPipeline(", StringComparison.Ordinal)));
        Assert.Equal(made, gone, "each refused pipeline is destroyed");
    }

    /// <summary>
    /// A session of edits has no end: each of forty frame programs with a new shader and a new push layout is made ready and drawn, through the
    /// node's Frames, and what the ones before were made of is gone. One that is refused leaves the one before it drawn, and the log says why.
    /// </summary>
    [Law("gpu/edits")]
    public static void Edits() {
        using var s = new GpuStandIn(new GpuStandIn.Machine());
        var (slice, _, shaders) = Programs();
        s.Serve(shaders[0]);
        var (schema, region, area) = (s.Room(Plans.Slice.PresentSchema.Bytes), Region(s), s.Room((int)s.Call("Frames", "room")));
        var layout = new Layouts(GpuStandIn.Compiled, "Frames", "Area");
        *(ulong*)(area + layout["os"]) = (1280UL << 32) | 720;
        Publish(region, 1);
        Assert.Equal(1L, s.Call("Frames", "open", s.Table, area, 0) & 1, "the window opens");
        ulong Drawn(int scene, nint program) {
            for (var f = 0; f < 6; f++) {
                s.Call("Frames", "frame", s.Table, area, scene, region, schema, program, 16, 60, 0);
                s.Apart(() => s.Call("Frames", "swapchain", s.Table, area));
            }
            return new Places(area, layout)["drawing_number"];
        }
        nint Edited(int edit, bool served = true) {
            byte[] shader = [.. shaders[1], (byte)edit, 0, 0, 0];
            if (served) {
                s.Serve(shader);
            }
            var program = FrameProgram.Decode(slice);
            return s.Serve((program with { Passes = program.Passes.Select(p => p with { Fragment = Digest.Of(shader), PushLayout = Digest.Of(shader) }).ToArray() }).Encode());
        }
        var objects = 0;
        for (var edit = 1; edit <= 40; edit++) {
            Assert.Equal((ulong)edit, Drawn(edit, Edited(edit)), $"edit {edit} is drawn");
            objects = edit == 3 ? s.Objects : objects;
        }
        Assert.Equal(objects, s.Objects, "what is made for an edit goes with it: as many objects after the fortieth as after the third");
        Assert.Equal(40UL, Drawn(41, Edited(41, served: false)), "with a shader missing the program before is drawn on");
        Assert.Equal(40UL, Drawn(42, s.Serve(slice[..40])), "and where the program is cut short");
        Assert.Equal(40UL, Drawn(43, s.Room(Digest.Of("none"u8).Bytes)), "and where the store has none");
        foreach (var why in new[] { "a shader is missing, or the driver makes no pipeline of it", "its bytes are cut short", "the store does not have it" }) {
            Assert.Equal(1, s.Lines.Count(l => l.StartsWith("log FRM10: ", StringComparison.Ordinal) && l.Contains(why, StringComparison.Ordinal)), $"the log says once: {why}");
        }
        Assert.Equal(44UL, Drawn(44, Edited(44)), "and the next good one is drawn");
    }

    /// <summary>
    /// What a frame costs the engine's own code (pace to the end of present, through src/node/frames.puck), with a driver and a host that do
    /// nothing: the rest of a frame's time is theirs. A record and not a bar.
    /// </summary>
    [Law("measure/gpu-frame", Alone = true, Slow = true)]
    public static void FrameCost() {
        const int Batches = 201, Batch = 500;
        using var s = new GpuStandIn(new GpuStandIn.Machine { Quiet = true }) { Records = false };
        var (slice, _, shaders) = Programs();
        foreach (var shader in shaders) {
            s.Serve(shader);
        }
        var (program, schema, region, area) = (s.Serve(slice), s.Room(Plans.Slice.PresentSchema.Bytes), Region(s), s.Room((int)s.Call("Frames", "room")));
        *(ulong*)(area + new Layouts(GpuStandIn.Compiled, "Frames", "Area")["os"]) = (1280UL << 32) | 720;
        Publish(region, 1);
        Assert.Equal(1L, s.Call("Frames", "open", s.Table, area, 0) & 1, "the window opens");
        s.Hush();
        var (door, export) = s.Entered("Frames", "frame", 9);
        long Frame() => ((delegate* unmanaged<long, long, long, long, long, long, long, long, long, long, long>)door)(export, s.Table, area, 1, region, schema, program, 16, 60, 0);
        Frame();
        s.Call("Frames", "swapchain", s.Table, area);
        var times = new double[Batches];
        AgainstClang.Pinned(() => {
            for (var i = -20; i < Batches; i++) {
                var from = System.Diagnostics.Stopwatch.GetTimestamp();
                for (var f = 0; f < Batch; f++) {
                    Frame();
                }
                if (i >= 0) {
                    times[i] = System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalNanoseconds / Batch;
                }
            }
        });
        Array.Sort(times);
        Assert.Equal(1L, Frame(), "the scene is drawn");
        // A frame comes once in 16 ms, and what ran meanwhile has the processor's caches: here 8 MiB of other memory, read between two frames.
        const int Cold = 4000, Other = 8 << 20;
        var (cold, sum) = (new double[Cold], 0L);
        var other = (byte*)s.Room(Other);
        AgainstClang.Pinned(() => {
            for (var i = 0; i < Cold; i++) {
                for (var at = 0; at < Other; at += 64) {
                    sum += other[at];
                }
                var from = System.Diagnostics.Stopwatch.GetTimestamp();
                Frame();
                cold[i] = System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalNanoseconds;
            }
        });
        Array.Sort(cold);
        Assert.Equal(0L, sum, "the other memory is read");
        Console.WriteLine($"after other work has the caches it costs {cold[(Cold / 10)..(Cold * 9 / 10)].Average():F0} ns (the mean of the middle 80 of 100)");
        Console.WriteLine($"a frame of the slice costs the engine's own code {times[Batches / 2]:F0} ns (the 10th to the 90th of 100 batches: {times[Batches / 10]:F0} to {times[Batches * 9 / 10]:F0})");
    }
}
