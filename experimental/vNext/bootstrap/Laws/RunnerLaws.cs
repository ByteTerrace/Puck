using System.Diagnostics;

namespace Puck.Laws;

static class RunnerLaws {
    static void Check(string[] args, int exit, params string[] expected) {
        Law[] laws = [
            new("elf/host", () => throw new LawFailure("not run: Linux only")),
            new("gpu/draw", () => throw new LawFailure("not run: no Vulkan device")),
            new("spirv/emit", () => { }),
            new("costly/check", () => throw new LawFailure("expensive failure"), Slow: true),
            new("bad/check", () => throw new LawFailure("wrong result")),
            new("bad/error", () => throw new InvalidOperationException("not run: unexpected error"))
        ];
        using var output = new StringWriter();
        var code = Runner.Run(args, laws, output);
        var text = output.ToString();
        Assert.Equal(exit, code, text);
        foreach (var s in expected) Assert.True(text.Contains(s, StringComparison.Ordinal), $"expected '{s}' in {text}");
    }

    [Law("runner/filter-any")]
    static void Filters() {
        Check(["gpu/", "spirv/", "draw"], 0, "not run: no Vulkan device", "pass spirv/emit", "1 of 2 laws hold, 0 failed, 1 not run");
        Check(["--list", "gpu/", "spirv/"], 0, "gpu/draw" + Environment.NewLine + "spirv/emit");
        Check(["absent"], 1, "no law matches");
    }

    /// <summary>A law that runs another in a child asks for it by its whole name: a filter also takes every law whose name goes on from it.</summary>
    [Law("runner/names-one-law")]
    static void NamesOneLaw() {
        Law[] laws = [new("step/replay", () => { }), new("step/replay-silent", () => throw new LawFailure("not asked for")), new("step/other", () => { })];
        string Said(int exit, params string[] args) {
            using var output = new StringWriter();
            Assert.Equal(exit, Runner.Run(args, laws, output), output.ToString());
            return output.ToString();
        }
        Assert.True(Said(0, "--law", "step/replay").Contains("1 of 1 laws hold, 0 failed", StringComparison.Ordinal), "the law named, alone");
        Assert.True(Said(0, "--law", "step/replay", "other").Contains("2 of 2 laws hold, 0 failed", StringComparison.Ordinal), "and beside it what a filter selects");
        Assert.True(Said(1, "--law", "step/repla").Contains("none is 'step/repla'", StringComparison.Ordinal), "a part of a name is no name");
        Assert.True(Said(1, "--law").Contains("a law's whole name", StringComparison.Ordinal), "an option without its name");
    }

    /// <summary>
    /// Each law's memory is its own: one that takes too much for a moment, one that leaks, and the one that takes what all keep past its
    /// bound fail by name, though each passed on its own terms, and the laws after it are not blamed. One that names a larger bound has it.
    /// </summary>
    [Law("runner/peak-bound", Most = 144)]
    static void PeakBound() {
        const long MiB = 1L << 20;
        var (held, peak) = (10 * MiB, 10 * MiB);
        var meter = new Meter(() => held, () => peak, () => { });
        void Takes(long more) {
            held += more * MiB;
            Seen(meter);
            held -= more * MiB;
        }
        Law[] laws = [
            new("a/small", () => Takes(60)), new("b/greedy", () => Takes(90)), new("c/after", () => { }), new("d/named", () => Takes(200), Most: 208), new("e/after", () => Takes(60)),
            new("f/leaks", () => held += 30 * MiB), new("g/after", () => { }), new("h/driver", () => held += 30 * MiB, Keeps: 64),
            // Over before a sample falls inside, and the highest the process has been.
            new("i/spike", () => peak = held + (100 * MiB)),
            .. Enumerable.Range(1, 5).Select(n => new Law($"j/drip-{n}", () => held += 20 * MiB)), new("k/wrong", () => { held += 30 * MiB; throw new LawFailure("its own reason"); }),
        ];
        using var output = new StringWriter();
        Assert.Equal(1, Runner.Run([], laws, output, meter), "the run fails");
        var text = output.ToString();
        string Line(string name) => text.Split(Environment.NewLine).Single(l => l.Contains($" {name} (", StringComparison.Ordinal));
        foreach (var name in new[] { "a/small", "c/after", "d/named", "e/after", "g/after", "h/driver", "j/drip-1", "j/drip-2", "j/drip-3" }) {
            Assert.True(Line(name).StartsWith("pass ", StringComparison.Ordinal), text);
        }
        foreach (var (name, why) in new[] {
            ("b/greedy", "it took 90 MiB above the 10 it began with, and its bound is 80"), ("f/leaks", "it leaks: 30 MiB stay held after it, and its bound is 24"),
            ("i/spike", "it took 100 MiB above the 70 it began with"), ("j/drip-4", "the laws so far keep 140 MiB between them, 20 of it since this one, and the bound is 128"), ("k/wrong", "its own reason"),
        }) {
            Assert.True(Line(name).StartsWith($"FAIL {name}", StringComparison.Ordinal) && Line(name).Contains(why, StringComparison.Ordinal), $"{name}: {why} in\n{text}");
        }
        Assert.True(text.Contains("the largest law took 200 of 208 (d/named)", StringComparison.Ordinal), text);

        // The same of this process: memory that is really taken, and a static that really keeps it.
        using var real = new StringWriter();
        Law[] own = [
            new("real/takes", () => { var b = new byte[90 << 20]; b.AsSpan().Fill(1); Thread.Sleep(100); GC.KeepAlive(b); }), new("real/after", () => { }),
            new("real/leaks", () => (leaked = new byte[30 << 20]).AsSpan().Fill(1)), new("real/last", () => { }),
        ];
        var code = Runner.Run([], own, real);
        leaked = null;
        text = real.ToString();
        Assert.True(code == 1 && Line("real/takes").StartsWith("FAIL", StringComparison.Ordinal) && Line("real/leaks").Contains("it leaks: 3", StringComparison.Ordinal), text);
        Assert.True(Line("real/after").StartsWith("pass", StringComparison.Ordinal) && Line("real/last").StartsWith("pass", StringComparison.Ordinal), text);
        Assert.True(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes <= 512L << 20, "the collector is told the heap's limit");
    }

    static byte[]? leaked;

    /// <summary>What a law no longer uses is not what it takes: this one makes 160 MiB and holds nothing of it.</summary>
    [Law("runner/garbage", Most = 48)]
    static void Garbage() {
        for (var made = 0; made < 42; made++) {
            for (var n = 0; n < 200; n++) {
                new byte[20_000].AsSpan().Fill(1);  // small, so that only the first generation's budget says when the collector looks by itself
            }
            Seen(Meter.Own);
        }
    }

    /// <summary>
    /// A law is measured alike whatever cache the processor has: the collector lets that much garbage lie, and is told here that it is 96 MiB,
    /// then 4. Both children also hold what they are given, so one that takes too much still fails (<see cref="PeakBound"/>).
    /// </summary>
    [Law("runner/any-cache", Slow = true)]
    static void AnyCache() {
        foreach (var cache in new[] { "0x6000000", "0x400000" }) {
            var child = ChildRun.Of(ChildRun.Only("runner/garbage", "runner/peak-bound"), start => start.Environment["DOTNET_GCgen0size"] = cache);
            Console.WriteLine($"runner/any-cache: told of {cache} bytes, {child.Lines.FirstOrDefault(l => l.StartsWith("memory:", StringComparison.Ordinal))}");
            Assert.True(child.Held(2), $"with {cache}: {child.Summary}\n{string.Join('\n', child.Failures)}");
        }
    }

    /// <summary>
    /// A law that measures time has no collection forced on it, which would stop its threads, and another has. A child makes as much garbage in
    /// each, with the collector told to look by itself at none of it. The room a timed law has for that garbage is bounded, and what it keeps is not excused.
    /// </summary>
    [Law("runner/timed-undisturbed", Slow = true)]
    static void TimedUndisturbed() {
        var child = ChildRun.Of(ChildRun.Only("planted/timed", "planted/untimed"), start => {
            start.Environment[Plant] = "1";
            start.Environment["DOTNET_GCgen0size"] = "0x10000000";
        });
        Assert.True(child.Held(2), $"{child.Summary}\n{string.Join('\n', child.Failures)}");
        int Collected(string law) => int.Parse(child.Lines.Single(l => l.StartsWith($"{law} saw ", StringComparison.Ordinal)).Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture);
        Console.WriteLine($"runner/timed-undisturbed: over {Littered} MiB of garbage the timed law saw {Collected("timed")} collections, the other {Collected("untimed")}");
        Assert.Equal(0, Collected("timed"), "collections in a law that measures time");
        Assert.True(Collected("untimed") >= 3, $"collections in a law that does not: {Collected("untimed")}");

        const long MiB = 1L << 20;
        var held = 10 * MiB;
        var meter = new Meter(() => held, () => 0, () => { });
        void Holds(long more, long kept = 0) {
            held += more * MiB;
            Seen(meter);
            held -= (more - kept) * MiB;
        }
        Law[] laws = [
            new("a/plain", () => Holds(90)), new("b/timed", () => Holds(90), Timed: true), new("c/greedy", () => Holds(Runner.Most + Runner.Garbage + 2), Timed: true), new("d/leaks", () => Holds(30, 30), Timed: true),
        ];
        using var output = new StringWriter();
        Runner.Run([], laws, output, meter);
        var text = output.ToString();
        foreach (var said in new[] { "FAIL a/plain", "pass b/timed", "FAIL c/greedy", "it took 210 MiB", "its bound is 208", "FAIL d/leaks", "it leaks: 30 MiB" }) {
            Assert.True(text.Contains(said, StringComparison.Ordinal), $"'{said}' in\n{text}");
        }
    }

    /// <summary>How much garbage the planted laws make, in MiB: six of the meter's sweeps.</summary>
    const int Littered = 48;

    static void Litters(string law) {
        var before = GC.CollectionCount(0);
        for (var made = 0; made < Littered; made += 4) {
            for (var n = 0; n < 200; n++) {
                new byte[20_000].AsSpan().Fill(1);
            }
            Seen(Meter.Own);
        }
        Console.WriteLine($"{law} saw {GC.CollectionCount(0) - before} collections");
    }

    /// <summary>Waits until the meter has read twice more, so one whole reading lies inside, however busy the machine is.</summary>
    static void Seen(Meter meter) {
        for (var from = meter.Readings; meter.Readings < from + 2;) {
            Thread.Sleep(1);
        }
    }

    /// <summary>
    /// Memory that is there for a moment as a law ends, such as a background compile's, is gone later. Were the next laws still measured from
    /// the level it made, so much of what they leak and take would not be seen.
    /// </summary>
    [Law("runner/floor-falls")]
    static void FloorFalls() {
        const long MiB = 1L << 20;
        var held = 10 * MiB;
        var meter = new Meter(() => held, () => 0, () => { });
        void Holds(long more, long kept) {
            held += more * MiB;
            Seen(meter);
            held -= (more - kept) * MiB;
        }
        Law[] laws = [
            new("a/ends-busy", () => held += 8 * MiB), new("b/idle", () => held -= 8 * MiB), new("c/leaks", () => Holds(26, 26)),
            new("d/ends-busy", () => held += 8 * MiB), new("e/idle", () => held -= 8 * MiB), new("f/takes", () => Holds(85, 0)),
        ];
        using var output = new StringWriter();
        Runner.Run([], laws, output, meter);
        var text = output.ToString();
        Assert.True(text.Contains("FAIL c/leaks", StringComparison.Ordinal) && text.Contains("it leaks: 26 MiB", StringComparison.Ordinal), text);
        Assert.True(text.Contains("FAIL f/takes", StringComparison.Ordinal) && text.Contains("it took 85 MiB", StringComparison.Ordinal), text);
    }

    /// <summary>The meter counts what this process has had given to it, so a system short of memory that takes pages away from it changes nothing.</summary>
    [Law("runner/meter-under-pressure")]
    static unsafe void Pressure() {
        const nuint Bytes = 48u << 20;
        var before = Meter.Own.Settled();
        var at = Native.Memory.Allocate(Bytes);
        try {
            new Span<byte>((void*)at, (int)Bytes).Fill(7);
            static double MiB(long bytes) => bytes / 1048576.0;
            var held = Meter.Own.Held - before;
            Assert.True(Math.Abs(MiB(held) - 48) < 4, $"48 MiB written are held: {MiB(held):0.0}");
            var resident = Resident();
            PageOut(at, Bytes);
            var left = Resident();
            if (left > resident - (24L << 20)) {
                throw new LawFailure($"not run: the system took back only {MiB(resident - left):0.0} of 48 MiB when asked to (no swap?)");
            }
            Assert.True(Math.Abs(MiB(Meter.Own.Held - before) - 48) < 4, $"and held still, with {MiB(resident - left):0.0} MiB of it out of memory: {MiB(Meter.Own.Held - before):0.0}");
        } finally {
            Native.Memory.Free(at, Bytes);
        }
    }

    static long Resident() {
        using var p = Process.GetCurrentProcess();
        return p.WorkingSet64;
    }

    /// <summary>Asks the system to put pages out of memory: MADV_PAGEOUT on Linux (madvise(2)), and on Windows the whole working set.</summary>
    static void PageOut(nint at, nuint bytes) {
        if (OperatingSystem.IsWindows()) {
            _ = K32EmptyWorkingSet(-1);
        } else {
            _ = madvise(at, bytes, 21);
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern int K32EmptyWorkingSet(nint process);
    [System.Runtime.InteropServices.DllImport("libc")] static extern int madvise(nint at, nuint bytes, int advice);

    /// <summary><c>--memory</c> says what each law and fixture took and kept beside its bounds, of those that ran, and judges nothing by it.</summary>
    [Law("runner/memory-figures")]
    static void MemoryFigures() {
        const long MiB = 1L << 20;
        string Said(params string[] args) {
            var (held, peak) = (10 * MiB, 10 * MiB);
            var meter = new Meter(() => held, () => peak, () => { });
            void Holds(long more, long kept = 0) {
                held += more * MiB;
                Seen(meter);
                held -= (more - kept) * MiB;
            }
            var node = new Shared<int>("the node", () => { Holds(100, 50); return 1; }, most: 112, keeps: 64) { Meter = meter };
            Law[] laws = [new("a/small", () => Holds(12)), new("b/asks", () => { _ = node.Value; Holds(60, 5); }, Most: 96, Keeps: 32), new("c/greedy", () => Holds(85)), new("d/absent", () => throw new LawFailure("not run: no such thing"))];
            using var output = new StringWriter();
            Assert.Equal(1, Runner.Run(args, laws, output, meter), output.ToString());
            return output.ToString();
        }
        static string[] Figures(string text) => [.. text.Split(Environment.NewLine).Where(l => l.StartsWith("memory of ", StringComparison.Ordinal))];
        var text = Said("--memory");
        Assert.Equal("memory of a/small: took 12 of 80, keeps 0 of 24\nmemory of b/asks: took 60 of 96, keeps 5 of 32\nmemory of c/greedy: took 85 of 80, keeps 0 of 24\nmemory of the fixture 'the node': took 100 of 112, keeps 50 of 64",
            string.Join('\n', Figures(text)), text);
        var plain = Said();
        Assert.Equal(0, Figures(plain).Length, plain);
        static string Results(string text) => string.Join('\n', text.Split(Environment.NewLine).Where(l => !l.StartsWith("memory of ", StringComparison.Ordinal)).Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"\([0-9.]+ ms\)|; the machine: .*", "")));
        Assert.Equal(Results(plain), Results(text), "the same verdicts with it as without");
    }

    /// <summary>
    /// A shared fixture's cost is its own: whichever law asks first, each law has the same verdict and took the same, and a fixture past its
    /// own bounds is named with the law that asked. One made of another is charged for its own part.
    /// </summary>
    [Law("runner/fixtures-pay-for-themselves")]
    static void Fixtures() {
        const long MiB = 1L << 20;
        string Run(params string[] order) {
            var (held, peak) = (10 * MiB, 10 * MiB);
            var meter = new Meter(() => held, () => peak, () => { });
            void Holds(long more, long kept = 0) {
                held += more * MiB;
                Seen(meter);
                held -= (more - kept) * MiB;
            }
            var node = new Shared<int>("the node", () => { Holds(100, 50); return 1; }, most: 112, keeps: 64) { Meter = meter };
            var mapped = new Shared<int>("the node, mapped", () => { var n = node.Value; Holds(20, 10); return n + 1; }) { Meter = meter };
            var huge = new Shared<int>("too much", () => { Holds(90, 0); return 1; }) { Meter = meter };
            var leaky = new Shared<int>("a leak", () => { Holds(40, 30); return 1; }) { Meter = meter };
            var broken = new Shared<int>("broken", () => throw new LawFailure("it cannot be made")) { Meter = meter };
            var laws = new Dictionary<string, Law>(StringComparer.Ordinal) {
                ["plain"] = new("plain", () => Holds(70)), ["asks"] = new("asks", () => { Holds(30); _ = node.Value; Holds(70); }), ["deeper"] = new("deeper", () => { _ = mapped.Value; Holds(60); _ = node.Value; Holds(70); }),
                ["greedy"] = new("greedy", () => { _ = node.Value; Holds(85); }), ["leaks"] = new("leaks", () => { _ = node.Value; Holds(30, 26); }),
                ["huge"] = new("huge", () => _ = huge.Value), ["leaky"] = new("leaky", () => _ = leaky.Value), ["broken"] = new("broken", () => _ = broken.Value),
            };
            using var output = new StringWriter();
            // The runner sorts by name, and a name's first letter is its turn here.
            Runner.Run([], order.Select((n, i) => laws[n] with { Name = $"{(char)('a' + i)}/{n}" }), output, meter);
            return output.ToString();
        }
        static string Verdicts(string text) => string.Join('\n', text.Split(Environment.NewLine).Where(l => l.Contains('/', StringComparison.Ordinal) && !l.StartsWith("memory", StringComparison.Ordinal))
            .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"[a-z]/| \([0-9.]+ ms\)|the [0-9]+ it began |; the machine: .*", "")).Order(StringComparer.Ordinal));
        string[] names = ["plain", "asks", "deeper", "greedy", "leaks"];
        const string want = "FAIL greedy: it took 85 MiB above with, and its bound is 80; bound what it makes, or give it a larger Most and say why\n"
            + "FAIL leaks: it leaks: 26 MiB stay held after it, and its bound is 24; free what it makes, or give it a larger Keeps and say why\npass asks\npass deeper\npass plain";
        for (var first = 0; first < names.Length; first++) {
            var text = Run([.. names[first..], .. names[..first]]);
            Assert.Equal(want, Verdicts(text), $"{names[first]} first:\n{text}");
        }
        foreach (var name in names) {
            var text = Run(name);
            Assert.Equal(want.Split('\n').Single(l => l.Contains($" {name}", StringComparison.Ordinal)), Verdicts(text), $"{name} alone:\n{text}");
        }
        foreach (var (name, why) in new[] {
            ("huge", "the fixture 'too much', which it was the first to ask for, took 90 MiB to make, and its bound is 80"),
            ("leaky", "the fixture 'a leak', which it was the first to ask for, keeps 30 MiB, and its bound is 24"), ("broken", "it cannot be made"),
        }) {
            var text = Run(name, "plain");
            Assert.True(text.Contains($"FAIL a/{name}", StringComparison.Ordinal) && text.Contains(why, StringComparison.Ordinal) && text.Contains("pass b/plain", StringComparison.Ordinal), $"{name}: {why} in\n{text}");
        }
    }

    /// <summary>
    /// One windowed law at a time has the desktop, whether it runs on Windows or in WSL, whose windows WSLg puts on the same desktop. Another
    /// program holds it here as a law of another checkout would, through Windows' own mutex; killed, it lets go.
    /// </summary>
    [Law("runner/desktop-turns")]
    static void DesktopTurns() {
        // A thread of this process is another holder like any other, wherever the laws run.
        using (Desktop.Turn()) {
            using (Desktop.Turn()) { }
            string? told = null;
            var other = new Thread(() => {
                try {
                    using var turn = Desktop.Turn(TimeSpan.FromMilliseconds(300));
                } catch (LawFailure e) {
                    told = e.Message;
                }
            });
            other.Start();
            other.Join();
            Assert.True(told?.StartsWith("not run: ", StringComparison.Ordinal) == true, $"a second taker waits its time and says why it did not run: {told ?? "it took the desktop too"}");
        }
        var shell = OperatingSystem.IsWindows() ? "powershell.exe" : "/mnt/c/Windows/System32/WindowsPowerShell/v1.0/powershell.exe";
        if (!OperatingSystem.IsWindows() && !File.Exists(shell)) {
            return;  // no Windows beside this one
        }
        Process Outsider(int wait, string says) {
            var p = Process.Start(new ProcessStartInfo(shell, ["-NoProfile", "-NonInteractive", "-Command",
                $"$m = [Threading.Mutex]::new($false, 'puck-vnext-laws-desktop'); $got = try {{ $m.WaitOne({wait}) }} catch {{ $true }}; [Console]::Out.WriteLine($(if ($got) {{ 'held' }} else {{ 'busy' }})); [void][Console]::In.ReadLine(); if ($got) {{ $m.ReleaseMutex() }}"]) {
                RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false,
            })!;
            string? said;
            using (Watch.Waiting(() => "the desktop, which another checkout's laws have")) {
                said = p.StandardOutput.ReadLine();
            }
            if (says == "held" && said == "busy") {
                throw new LawFailure($"not run: the laws of another checkout kept the desktop for {wait / 1000} seconds");
            }
            Assert.Equal(says, said, $"another program asks for the desktop for {wait} ms");
            return p;
        }
        static void Ends(Process p) {
            p.StandardInput.Close();
            Assert.True(p.WaitForExit(20_000), "the other program ends");
            p.Dispose();
        }
        var holder = Outsider(240_000, "held");
        var taken = true;
        try {
            Desktop.Turn(TimeSpan.FromSeconds(1)).Dispose();
        } catch (LawFailure e) when (e.NotRun) {
            taken = false;
        }
        Assert.True(!taken, $"a law does not take the desktop while another program has it{(holder.HasExited ? $"; that program ended with {holder.ExitCode}" : "")}");
        Ends(holder);
        using (Desktop.Turn()) {
            Ends(Outsider(500, "busy"));
        }
        holder = Outsider(240_000, "held");
        holder.Kill(true);
        holder.Dispose();
        using (Desktop.Turn()) { }
    }

    /// <summary>
    /// Every door by which a law calls Puck code by name refuses a call of too few arguments, and of too many: a missing one would be
    /// whatever its register or stack slot held, so the law would check some other call than it says, and differently each time.
    /// </summary>
    [Law("runner/argument-count")]
    static void ArgumentCount() {
        void Refuses(string door, Action call) {
            try {
                call();
            } catch (LawFailure e) when (e.Message.Contains("arguments", StringComparison.Ordinal)) {
                return;
            }
            throw new LawFailure($"{door} took a call of the wrong count");
        }
        using (var two = Native.Load("module t\n\nfn @two(%a: u64, %b: u64) -> (u64) effect node {\n  %r = add.wrap %a, %b\n  return %r\n}\n", ["two"])) {
            Assert.Equal(7L, two.Call("two", 3, 4), "two arguments for two");
            Refuses("Native.Call", () => two.Call("two", 3));
            Refuses("Native.Call", () => two.Call("two", 3, 4, 5));
            Refuses("Enter.Puck", () => Enter.Puck(two.Body("two"), 1, 2, 3, 4, 5, 6, 7));
        }
        var c = new Compiler.Session().Compile([new Compiler.Source("t.puck", "module Sums\nexport fn sum(a: u64, b: u64) -> u64 { return wrap(a + b) }\n")], false);
        using (var mapped = new MappedModules(c, "Sums")) {
            Assert.Equal(7UL, mapped.Call("Sums", "sum", 3, 4), "two arguments for two");
            Refuses("MappedModules.Call", () => mapped.Call("Sums", "sum", 3));
        }
        using var store = new StoreDirectory();
        using var stub = new StubCode(store.Path, 1 << 20);
        Assert.True(stub.Host("now_ns") != 0, "none for none");
        Refuses("StubCode.Host", () => stub.Host("now_ns", 1));
        Refuses("StubCode.Call", () => stub.Call("Map.export_address", 0));
    }

    /// <summary>
    /// A law that runs on is named while it does, and one that passes its bound fails by name and ends the run, which says how many it did not
    /// reach. A wait for the desktop another checkout has is not its time.
    /// </summary>
    [Law("runner/time-bound")]
    static void TimeBound() {
        (int Code, string Text, bool Ended) Timed(params Law[] laws) {
            using var output = new StringWriter();
            var ended = new ManualResetEventSlim();
            hung = ended;
            var code = Runner.Run([], laws, output, null, TimeSpan.FromSeconds(0.1), ended.Set);
            return (code, output.ToString(), ended.IsSet);
        }
        var (code, text, ended) = Timed(new("a/quick", () => { }), new("b/slow", () => Thread.Sleep(350), Within: 30), new("c/waits", () => { using (Watch.Waiting(() => "nothing")) { Thread.Sleep(600); } }, Within: 0.4));
        Assert.True(code == 0 && !ended && text.Contains("running: b/slow, 0 s of the 30 it may take", StringComparison.Ordinal), text);
        Assert.True(!text.Contains("running: a/quick", StringComparison.Ordinal) && !text.Contains("running: c/waits", StringComparison.Ordinal) && text.Contains("3 of 3 laws hold", StringComparison.Ordinal), text);
        (code, text, ended) = Timed(new("a/holds", () => { }), new("b/hangs", () => hung!.Wait(), Within: 0.3), new("c/after", () => { }), new("d/after", () => { }));
        Assert.True(code == 1 && ended && text.Contains("FAIL b/hangs", StringComparison.Ordinal) && text.Contains("and its bound is 0.3", StringComparison.Ordinal), text);
        Assert.True(text.Contains("1 of 4 laws hold, 1 failed, 0 not run, 0 skipped, 2 not reached", StringComparison.Ordinal) && !text.Contains("after (", StringComparison.Ordinal), text);
    }

    static ManualResetEventSlim? hung;

    /// <summary>What a law says beside its name is what the runner holds it to.</summary>
    [Law("runner/attributes-hold")]
    static void AttributesHold() {
        var laws = Runner.Discover().ToLookup(l => l.Name, StringComparer.Ordinal);
        var said = 0;
        foreach (var law in typeof(Runner).Assembly.GetTypes().SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            .SelectMany(m => m.GetCustomAttributes(typeof(LawAttribute), false).Cast<LawAttribute>())) {
            var held = laws[law.Name].Single();
            Assert.Equal((law.Slow, law.Most, law.Keeps, law.Within, law.Timed), (held.Slow, held.Most, held.Keeps, held.Within, held.Timed), $"{law.Name}: Slow, Most, Keeps, Within and Timed");
            said += law.Within != Runner.Within ? 1 : 0;
        }
        Assert.True(said > 3, $"some laws name their own time ({said})");
    }

    /// <summary>
    /// The same of a whole run: a child runner whose law hangs in native code, with a program of its own running, ends by itself with a
    /// failure, and that program ends with it.
    /// </summary>
    [Law("runner/hang-ends")]
    static void HangEnds() {
        var child = ChildRun.Of(ChildRun.Only("planted/hangs"), start => start.Environment[Plant] = "1");
        Assert.True(child.Exit == 1 && child.Failures.Any(l => l.StartsWith("FAIL planted/hangs", StringComparison.Ordinal)), $"the run ends with its law's failure: exit {child.Exit}, {string.Join(" | ", child.Lines)}");
        Assert.True(child.Summary.StartsWith("0 of 1 laws hold, 1 failed", StringComparison.Ordinal), child.Summary);
        var started = int.Parse(child.Lines.Single(l => l.StartsWith("started ", StringComparison.Ordinal))[8..], System.Globalization.CultureInfo.InvariantCulture);
        for (var i = 0; Running(started); i++) {
            Assert.True(i < 100, $"the program the law started, {started}, ended with the run");
            Thread.Sleep(50);
        }
        static bool Running(int id) {
            try {
                using var p = Process.GetProcessById(id);
                return !p.HasExited && p.ProcessName.Contains("dotnet", StringComparison.OrdinalIgnoreCase);
            } catch (ArgumentException) {
                return false;
            }
        }
    }

    /// <summary>
    /// A law that opens a graphics device has the card to itself, as one that opens a window has the desktop: it is one turn, of the whole
    /// machine, taken where the device is opened. One that waits for it says so, and which run has it; and one whose time is measured, or
    /// that fails, says what else the machine did.
    /// </summary>
    [Law("runner/card-turns", Slow = true)]
    static void CardTurns() {
        string? told = null;
        using (Desktop.Turn()) {
            var other = new Thread(() => {
                try {
                    Gpu.Open(TimeSpan.FromMilliseconds(300)).Dispose();
                } catch (LawFailure e) {
                    told = e.Message;
                }
            });
            other.Start();
            other.Join();
        }
        if (told?.StartsWith("not run: no Vulkan device", StringComparison.Ordinal) == true) {
            throw new LawFailure(told);
        }
        Assert.True(told?.Contains("another run did not give up the desktop and the graphics card", StringComparison.Ordinal) == true, $"a device is not opened while another has the turn: {told ?? "it was opened"}");

        // Another run, as another checkout's would be: the runner as a program of its own.
        var runner = Path.ChangeExtension(typeof(RunnerLaws).Assembly.Location, OperatingSystem.IsWindows() ? ".exe" : null);
        var start = new ProcessStartInfo(runner, ChildRun.Only("planted/holds")) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        start.Environment[Plant] = "1";
        using var run = Process.Start(start)!;
        try {
            Assert.Equal("holding", run.StandardOutput.ReadLine(), "the other run has the turn");
            using var output = new StringWriter();
            Runner.Run([], [
                new("a/timed", () => { }, Slow: true), new("b/quick", () => { }), new("c/waits", () => Desktop.Turn(TimeSpan.FromSeconds(3)).Dispose()), new("d/fails", () => throw new LawFailure("its own reason")),
            ], output);
            var text = output.ToString();
            string Line(string start) => text.Split(Environment.NewLine).SingleOrDefault(l => l.StartsWith(start, StringComparison.Ordinal)) ?? throw new LawFailure($"a line '{start}' in\n{text}");
            var who = $"has the machine's turn in planted/holds, process {run.Id} of {Paths.Root}";
            Assert.True(Line("waiting: c/waits, 2 s for the desktop and the graphics card").Contains(who, StringComparison.Ordinal), text);
            Assert.True(Line("c/waits (").Contains("not run: in 3 seconds another run did not give up the desktop and the graphics card", StringComparison.Ordinal) && Line("c/waits (").Contains(who, StringComparison.Ordinal), text);
            foreach (var line in new[] { Line("pass a/timed"), Line("FAIL d/fails") }) {
                // A third checkout's run may be named before this one.
                Assert.True(line.Contains("; the machine: others used ", StringComparison.Ordinal) && line.Contains("and other laws ran: ", StringComparison.Ordinal) && line.Contains(who, StringComparison.Ordinal), text);
            }
            Assert.True(!Line("pass b/quick").Contains("the machine", StringComparison.Ordinal), text);
        } finally {
            run.StandardInput.Close();
            Assert.True(run.WaitForExit(20_000), "the other run ends");
        }
        Assert.Equal(2.5, Circumstances.Others(new(100, 10), new(112, 12), 4), "twelve seconds of processors in four, two of them ours");
    }

    const string Plant = "PUCK_LAWS_PLANT";

    /// <summary>Laws only a child of runner/hang-ends has.</summary>
    [LawSource]
    static IEnumerable<Law> Planted() {
        if (Environment.GetEnvironmentVariable(Plant) != "1") {
            yield break;
        }
        yield return new("planted/waits", () => Thread.Sleep(Timeout.Infinite));
        yield return new("planted/timed", () => Litters("timed"), Timed: true);
        yield return new("planted/untimed", () => Litters("untimed"));
        yield return new("planted/holds", () => {
            using var turn = Desktop.Turn();
            Console.WriteLine("holding");
            Console.In.ReadToEnd();
        });
        yield return new("planted/hangs", () => {
            using var p = Process.Start(new ProcessStartInfo("dotnet", [typeof(RunnerLaws).Assembly.Location, .. ChildRun.Only("planted/waits")]) { UseShellExecute = false })!;
            Console.WriteLine($"started {p.Id}");
            p.WaitForExit();
        }, Within: 3);
    }

    [Law("runner/fast")]
    static void Fast() {
        Check(["--fast", "costly/", "spirv/", "elf/"], 0, "skip costly/check (slow)", "pass spirv/emit",
            "1 of 3 laws hold, 0 failed, 1 not run, 1 skipped");
        Check(["costly/", "spirv/"], 1, "FAIL costly/check", "expensive failure", "1 of 2 laws hold, 1 failed");
        Check(["--fast", "costly/"], 1, "skip costly/check (slow)", "1 skipped", "no law left");
        Check(["--fast", "--require", "costly/", "costly/", "spirv/"], 1, "FAIL costly/check");
    }

    [Law("runner/required-prefix")]
    static void Require() {
        Check(["elf/"], 0, "not run: Linux only", "0 of 1 laws hold, 0 failed, 1 not run");
        Check(["elf/", "gpu/", "--require", "gpu/"], 1, "FAIL gpu/draw", "0 of 2 laws hold, 1 failed, 1 not run");
        Check(["--require", "elf/", "--require", "gpu/", "elf/", "gpu/"], 1, "2 failed, 0 not run");
        Check(["--require", "gpu/", "spirv/"], 1, "gpu/");
        Check(["--require"], 1, "prefix");
        Check(["--require", "--list"], 1, "prefix");
        Check(["--requre", "gpu/"], 1, "--requre");
        Check(["bad/"], 1, "FAIL bad/check", "FAIL bad/error", "2 failed, 0 not run");
    }
}
