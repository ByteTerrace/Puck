using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Admission and retirement across worlds, recordings and releases, through the mapped node's exports.</summary>
public static class NodeAdmissionLaws {
    static Compiled Node => MappedModules.Node.Value;
    static WorldProduct Product => Node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux"));
    static ModuleProduct Scheduler => Node.Modules["Scheduler"];
    static Digest First => Slices.First.Worlds.Single().Plan.Hash;
    static Digest Next => Slices.Constant.Worlds.Single().Plan.Hash;
    static readonly Digest Release = Digest.Of("release 2"u8);

    static NodeHost Host() => new(Product, Node.Products.Concat(Slices.First.Products).Concat(Slices.Constant.Products));

    static Boot Boot(params BootWorld[] worlds) => new(BootReason.Fresh, Product.Plan.RunOrdinal, 1, Digest.Of("release 1"u8), Product.Plan.Hash, worlds);

    static BootWorld Recorded(NodeHost h, Digest id, int count) {
        var records = Enumerable.Range(1, count).Select(t => TickInput.Empty((ulong)t)).ToArray();
        return new BootWorld("slice", First, id, h.Store.Put(new Recording(id, records).Encode()));
    }

    static void Stop(NodeHost h) {
        h.Call(Scheduler, "stop", h.Table, h.Block);
        Assert.Equal(0u, h.Finish(), "the node stops");
    }

    static void Offer(NodeHost h, int i, Digest plan, int at) {
        using var names = new Room([.. plan.Bytes, .. Release.Bytes]);
        Assert.Equal(1UL, h.Call(Scheduler, "offer", h.Table, h.Block, i, names, names + 32, at), $"world {i} takes the offer");
    }

    // Unlike the golden vector these are the plans as composed, with real image names all the way into the chain.
    [Law("node/replay-schedule")]
    public static void ReplaySchedule() {
        var recording = NodeLaws.Record(Slice.World, Trace.Ticks);
        var model = NodeLaws.Model(Slice.World, recording, new NodeLaws.Leg(0, Slices.First.Worlds.Single(), "0.004"),
            new NodeLaws.Leg(301, Slices.Constant.Worlds.Single(), "0.006"));
        var expected = model.Skip(1).Select(t => $"world slice {Slice.World.ToString()[..8]}: tick {t.Tick} chain {t.Chain} state {t.State}").ToArray();
        var lines = Replay(recording, world => world, offer: true);
        var scheduled = Replay(recording, world => world with { Switches = new[] { new BootSwitch(301, Next) } }, offer: false);
        Assert.Equal(expected.Length, lines.Length, "one line per tick");
        Assert.Equal(lines.Length, scheduled.Length, "the boot schedule plays the same number of ticks");
        for (var i = 0; i < expected.Length; i++) {
            Assert.Equal(expected[i], lines[i], $"tick {i + 1} against the model");
            Assert.Equal(lines[i], scheduled[i], $"tick {i + 1} through the boot schedule and the offer path");
        }
    }

    [Law("node/boot-schedules")]
    public static void BootSchedules() {
        using var probe = new MappedModules(Node, "Boots");
        foreach (var name in new[] { "scheduled", "resumed", "refuse-switch-size", "refuse-switch-order", "refuse-switch-zero", "refuse-checkpoint-missing" }) {
            using var bytes = new Room(Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, "boot", name + ".hex"))));
            Assert.Equal(name is "scheduled" or "resumed" ? 1UL : 0UL, probe.Call("Boots", "good", bytes), name);
        }
    }

    [Law("node/replay-worlds")]
    public static void ReplayWorlds() {
        using var h = Host();
        var ids = new[] { Slice.World, Digest.Of("second world"u8) }.Order().ToArray();
        h.Start(Boot(
            Recorded(h, ids[0], 12) with { Switches = new[] { new BootSwitch(1, Next), new BootSwitch(9, First) } },
            Recorded(h, ids[1], 12) with { Switches = new[] { new BootSwitch(6, Next) } }));
        h.Settle();
        Stop(h);
        Assert.Equal((12UL, 12UL), (h.Number("worlds[0]/tick"), h.Number("worlds[1]/tick")), "both recordings played");
        for (ulong t = 1; t <= 12; t++) {
            Assert.Equal(t == 1 ? Next : t == 9 ? First : null, TickInput.Decode(h.Sealed(0, t)).Switch, $"first world tick {t}");
            Assert.Equal(t == 6 ? Next : null, TickInput.Decode(h.Sealed(1, t)).Switch, $"second world tick {t}");
        }
    }

    // Hold the generation that retired at 4 past the deadline at 8. Releasing it at 10 must only admit the edit at 14.
    [Law("node/replay-deadline")]
    public static void ReplayDeadline() {
        using var h = Host();
        var refused = "";
        h.Between = () => {
            switch (h.Number("worlds[0]/tick")) {
                case 1:
                    h.Call(Scheduler, "watch", h.Block, 0, 1);
                    break;
                case 10:
                    refused = System.Text.Encoding.ASCII.GetString(h.Store.Get(h.Digest("worlds[0]/report")));
                    h.Call(Scheduler, "watch", h.Block, 0, 0);
                    break;
            }
        };
        h.Start(Boot(Recorded(h, Slice.World, 18) with {
            Switches = new[] { new BootSwitch(4, Next), new BootSwitch(8, First), new BootSwitch(14, First) }
        }));
        h.Settle();
        Stop(h);
        Assert.True(refused.Contains($"plan {First}\noutcome refused prepare NOD15", StringComparison.Ordinal), $"the missed deadline is reported, got {refused}");
        for (ulong t = 1; t <= 18; t++) {
            Assert.Equal(t == 4 ? Next : t == 14 ? First : null, TickInput.Decode(h.Sealed(0, t)).Switch, $"tick {t}");
        }
        Assert.Equal(4UL, h.Number("worlds[0]/reports"), "genesis and one outcome per scheduled switch");
    }

    static string[] Replay(Recording recording, Func<BootWorld, BootWorld> schedule, bool offer) {
        using var h = Host();
        var last = 0UL;
        var ready = false;
        var switches = new List<(ulong Tick, Digest Plan)>();
        h.Between = () => {
            var tick = h.Number("worlds[0]/tick");
            if (tick == last) {
                return;
            }
            last = tick;
            if (offer && tick == 1) {
                Offer(h, 0, Next, 301);
            }
            if (tick == 300 && h.Number("worlds[0]/candidate/state") == 1) {
                var body = new Prepare(Slice.World, 0, default, First, Next, Prepare.Ready, "").Body();
                ready = body.AsSpan().SequenceEqual(h.Store.Get(h.Digest("worlds[0]/prepared")));
            }
            if (TickInput.Decode(h.Sealed(0, tick)).Switch is { } plan) {
                switches.Add((tick, plan));
            }
        };
        var world = new BootWorld("slice", First, Slice.World, h.Store.Put(recording.Encode()));
        h.Start(Boot(schedule(world)));
        h.Settle();
        Stop(h);
        Assert.True(ready, $"the edit is prepared and acknowledged before tick 301, last tick {last}");
        Assert.True(switches.SequenceEqual([(301UL, Next)]), $"one switch sealed at 301, got {string.Join(", ", switches)}");
        return h.Log.Where(l => l.Contains(": tick ", StringComparison.Ordinal)).ToArray();
    }

    [Law("front/host-interface")]
    public static unsafe void HostInterface() {
        const string source = """
            module Probe
            export fn digest() -> ptr { return address(host_interface_hash) }
            export fn octet(i: u32) -> u8 { return host_interface_hash[min(i, 31)] }
            """;
        static Compiled Compile(string text) => new Session().Compile([new Source("host.puck", text)], false);
        using var probe = new MappedModules(Compile(source), "Probe");
        var expected = HostTable.InterfaceHash.Bytes;
        Assert.Bytes(expected, new ReadOnlySpan<byte>((void*)probe.Call("Probe", "digest"), 32), "the built-in table names the ABI puckc uses");
        for (var i = 0; i < 32; i++) {
            Assert.Equal(expected[i], (byte)probe.Call("Probe", "octet", i), $"host interface byte {i}");
        }
        foreach (var (body, code) in new[] {
            ("const host_interface_hash: u32 = 0", "N002"),
            ("fn past() -> u8 { return host_interface_hash[32] }", "R005"),
            ("tick { let byte = host_interface_hash[0] }", "E002"),
        }) {
            var c = Compile($"module Probe\n{body}\n");
            Assert.Equal(code, string.Join(" ", c.Diagnostics.Select(d => d.Code)), body);
        }
    }

    // Record the world's tick counters at the instant of the real call, including duplicate calls the stub ignores.
    [Law("node/ready")]
    public static unsafe void Ready() {
        const string source = """
            module Probe
            cell seen
            export fn observe(a: ptr, b: ptr) {
              store(ptr, address(seen), a)
              store(ptr, address(seen) + 8, b)
            }
            export fn ready() {
              store(u64, address(seen) + 16, load(u64, load(ptr, address(seen))))
              store(u64, address(seen) + 24, load(u64, load(ptr, address(seen) + 8)))
              let was = add(u32, address(seen) + 32, 1)
            }
            export fn result() -> ptr { return address(seen) }
            """;
        foreach (var both in new[] { true, false }) {
            using var probe = new MappedModules(new Session().Compile([new Source("ready.puck", source)], false), "Probe");
            using var h = Host();
            var ids = new[] { Slice.World, Digest.Of("another world"u8) }.Order().ToArray();
            probe.Call("Probe", "observe", h.Place("worlds[0]/tick").At, h.Place("worlds[1]/tick").At);
            var entry = HostTable.Entries.ToList().FindIndex(e => e.Name == "ready");
            *(nint*)(h.Table + HostTable.Offset(entry)) = probe.Address("Probe", "ready");
            h.Start(Boot(Recorded(h, ids[0], 5), Recorded(h, ids[1], both ? 3 : 0)));
            h.Settle();
            Stop(h);
            var seen = (ulong*)probe.Call("Probe", "result");
            Assert.Equal(both ? (1UL, 1UL, 1UL) : (0UL, 0UL, 0UL), (seen[2], seen[3], seen[4]), "ready once at the first completed ticks, never if a world did not tick");
            var events = (nint)h.Call(Scheduler, "events");
            Assert.True(events != 0 && *(uint*)events == 1024, "the node initializes ring capacity before the first pump");
        }
    }

    /// <summary>
    /// A world whose saves are all missing or damaged, by their hashes, could be read by no release, so it does not keep a trial from being
    /// promoted: beside a world that ticks, ready comes with that tick, and alone once the node has run for five seconds after its verdict. A save that is
    /// whole and refused counts against the trial.
    /// </summary>
    [Law("node/trial-lost-saves")]
    public static unsafe void TrialLostSaves() {
        const string source = """
            module Probe
            cell seen
            export fn ready() { let was = add(u32, address(seen), 1) }
            export fn result() -> ptr { return address(seen) }
            """;
        var ids = new[] { Slice.World, Digest.Of("another world"u8) }.Order().ToArray();
        // A save as version 1 had it: whole by its hash, and no node of today reads it.
        Digest Refused(NodeHost h) => h.Store.Put(NodeLaws.Before(new Checkpoint(ids[0], 0, 5, default, First, default, default)));
        Digest Damaged(NodeHost h) {
            byte[] bytes = [1, 2, 3];
            h.Store.Corrupt(Digest.Of(bytes), bytes);
            return Digest.Of(bytes);
        }
        foreach (var (what, newer, older, beside, ready) in new (string, Func<NodeHost, Digest>, Func<NodeHost, Digest>?, bool, bool)[] {
            ("both missing", _ => Digest.Of("gone"u8), _ => Digest.Of("gone too"u8), false, true),
            ("the only one damaged", Damaged, null, false, true),
            ("one damaged, one missing, beside a world that ticks", Damaged, _ => Digest.Of("gone"u8), true, true),
            ("the only one refused", Refused, null, false, false),
            ("one damaged, one refused", Damaged, Refused, false, false),
            ("one refused, one missing, beside a world that ticks", Refused, _ => Digest.Of("gone"u8), true, false),
        }) {
            using var probe = new MappedModules(new Session().Compile([new Source("ready.puck", source)], false), "Probe");
            using var h = Host();
            *(nint*)(h.Table + HostTable.Offset(HostTable.Entries.ToList().FindIndex(e => e.Name == "ready"))) = probe.Address("Probe", "ready");
            var lost = new BootWorld("slice", First, ids[0], Digest.Zero) { Checkpoint = newer(h), Older = older?.Invoke(h) ?? Digest.Zero };
            h.Start(beside ? Boot(lost, Recorded(h, ids[1], 3)) : Boot(lost));
            h.Settle();
            Stop(h);
            Assert.True(h.Log.Any(l => l.EndsWith("; it has no other, so it does not start", StringComparison.Ordinal)), $"{what}: the world does not start; the log:\n{string.Join('\n', h.Log)}");
            Assert.Equal(ready ? 1u : 0u, *(uint*)probe.Call("Probe", "result"), $"{what}: ready; the log:\n{string.Join('\n', h.Log)}");
        }
    }

    [Law("node/trial", Slow = true)]
    public static void Trial() {
        var (headless, product) = MappedModules.Headless.Value;
        using var store = new StoreDirectory();
        store.Put(headless.Products.Concat(Slices.First.Products));
        var slice = Slices.First.Worlds.Single().Plan.Encode();
        var node = product.Plan.Encode();
        var active = Digest.Of("active"u8);
        var trial = Digest.Of("trial"u8);
        var zero = Digest.Zero;
        var platform = OperatingSystem.IsWindows() ? "win" : "linux";
        var manifest = store.Put(System.Text.Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 1\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode {platform} {store.Put(node)} {node.Length}\nworld slice {store.Put(slice)} {slice.Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n"));
        var path = Path.Combine(store.Path, "install");
        File.WriteAllText(path, InstallRecord.Sealed($"puck-install 1\nchannel test\nactive {active}\nprevious {zero}\ntrial {trial}\nattempts 1\nmanifest {manifest}\nsequence 1\n"));
        using var p = StubLaws.Start("run", store.Path, "--trial");
        try {
            // The node's worker says the world is accepted and the stub's promoter that the trial is promoted, each when it gets to it, so
            // either line may be first.
            var said = new List<string>();
            while (!said.Any(l => l.EndsWith(": accepted 0", StringComparison.Ordinal))) {
                var line = p.StandardOutput.ReadLineAsync();
                Assert.True(line.Wait(20_000) && line.Result is not null,
                    $"the trial accepts the world, got {(said.Count > 0 ? string.Join(" | ", said) : p.WaitForExit(5000) ? $"exit {p.ExitCode}" : "no log")}");
                said.Add(line.Result!);
            }
            InstallRecord Read() {
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(file);
                return InstallRecord.Parse(reader.ReadToEnd());
            }
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!p.HasExited && timer.Elapsed.TotalSeconds < 20) {
                var record = Read();
                if (record.Active == trial) {
                    Assert.Equal((active, zero, 0, 1), (record.Previous, record.Trial, record.Attempts, record.Worlds.Count), "the trial is promoted with its world installed");
                    return;
                }
                Thread.Sleep(10);
            }
            throw new LawFailure(p.HasExited ? $"trial stub exited with {p.ExitCode}" : "the running slice did not promote its stub within 20 seconds");
        } finally {
            if (!p.HasExited) {
                p.Kill(true);
                p.WaitForExit(10_000);
            }
        }
    }

    [Law("node/boot-refusal")]
    public static void BootRefusal() {
        using var h = Host();
        var wrong = Recorded(h, Slice.World, 1) with { World = Digest.Of("another world"u8) };
        h.Start(Boot(wrong));
        h.Settle();
        Stop(h);
        Assert.True(h.Log.Any(l => l.Contains("refused prepare NOD04", StringComparison.Ordinal)), "the recording belongs to another world");
        Assert.Equal((0UL, 0, 0, 0L), (h.Number("worlds[0]/state"), h.Views, h.Mapped, h.Committed("worlds")), "a refused world leaves its place, views, code and all the world's pages free");
    }

    // Refuse just the ready body's write, leaving the stub's store available for the refusal report.
    [Law("node/acknowledgement-write")]
    public static unsafe void AcknowledgementWrite() {
        const string source = """
            module Probe
            cell original
            foreign puck { fn keep(bytes: ptr, length: u64, digest: ptr) -> u32 }
            export fn install(entry: ptr) { store(ptr, address(original), entry) }
            export fn write(bytes: ptr, count: u64, digest: ptr) -> u32 {
              if count == 154 and load(u8, bytes + 4) == 46 { return 1 }
              return keep(load(ptr, address(original)), bytes, count, digest)
            }
            """;
        using var probe = new MappedModules(new Session().Compile([new Source("store.puck", source)], false), "Probe");
        using var h = Host();
        var entry = HostTable.Entries.ToList().FindIndex(e => e.Name == "store");
        var at = (nint*)(h.Table + HostTable.Offset(entry));
        probe.Call("Probe", "install", *at);
        *at = probe.Address("Probe", "write");
        var offered = false;
        h.Between = () => {
            if (!offered && h.Number("worlds[0]/tick") == 2) {
                offered = true;
                Offer(h, 0, Next, 4);
            }
        };
        h.Start(Boot(Recorded(h, Slice.World, 6)));
        h.Settle();
        Stop(h);
        Assert.True(Enumerable.Range(1, 6).All(t => TickInput.Decode(h.Sealed(0, (ulong)t)).Switch is null), "no switch without a stored acknowledgement");
        Assert.Equal((1, 3, 0UL), (h.Mapped, h.Views, h.Number("worlds[0]/reserved")), "the unacknowledged candidate gives back its resources");
        var report = System.Text.Encoding.ASCII.GetString(h.Store.Get(h.Digest("worlds[0]/report")));
        Assert.True(report.Contains($"plan {Next}\noutcome refused prepare ", StringComparison.Ordinal), $"the candidate has a refusal report, got {report}");
    }

    [Law("node/pad-identity")]
    public static void PadIdentity() {
        using var h = Host();
        byte[]? input = null;
        h.Between = () => {
            switch (h.Number("worlds[0]/tick")) {
                case 1 when h.Number("pads[0]") == 0:
                    var ring = (nint)h.Call(Scheduler, "events");
                    DeviceRing.Put(ring, 1, 0, uint.MaxValue, 123);
                    DeviceRing.Put(ring, 1, 1, 0, 45);
                    break;
                case 2:
                    input = h.Sealed(0, 2);
                    h.Call(Scheduler, "stop", h.Table, h.Block);
                    break;
            }
        };
        h.Start(Boot(new BootWorld("slice", First, Slice.World, Digest.Zero)));
        Assert.Equal(0u, h.Finish(), "the node stops");
        var want = TickInput.Empty(2) with { Commands = new[] { new Command(0, [123, 0, 0, 0, 0, 0]) } };
        Assert.Bytes(want.Encode(), input ?? [], "only the first pad drives the slice's seat, for every u32 device id");
    }

    [Law("node/unchanged-release")]
    public static void UnchangedRelease() {
        using var h = Host();
        var offered = false;
        h.Between = () => {
            if (!offered && h.Number("worlds[0]/tick") == 2) {
                offered = true;
                Offer(h, 0, First, 0);
            }
        };
        h.Start(Boot(Recorded(h, Slice.World, 5)));
        h.Settle();
        Stop(h);
        Assert.Equal(2UL, h.Number("worlds[0]/reports"), "one report per release, even when the plan is unchanged");
        var actual = h.Store.Get(h.Digest("worlds[0]/report"));
        var expected = new Report(Slice.World, default, 0, Release, First, true, 0, "").SigningInput();
        Assert.Equal(expected, System.Text.Encoding.ASCII.GetString(actual), "the new release names the plan already running from genesis");
        Assert.Equal(1UL, h.Number("worlds[0]/numbered"), "no second generation");
        Assert.True(Enumerable.Range(1, 5).All(t => TickInput.Decode(h.Sealed(0, (ulong)t)).Switch is null), "no switch in the stream");
    }

    [Law("node/recording-end")]
    public static void RecordingEnd() {
        using var h = Host();
        var offered = false;
        h.Between = () => {
            if (!offered && h.Number("worlds[0]/tick") == 2) {
                offered = true;
                Offer(h, 0, Next, 6);
            }
        };
        h.Start(Boot(Recorded(h, Slice.World, 5)));
        h.Settle();
        Stop(h);
        Assert.Equal((5UL, 3UL), (h.Number("worlds[0]/tick"), h.Number("worlds[0]/state")), "dormant at the last tick");
        Assert.Equal((1, 3, 0UL), (h.Mapped, h.Views, h.Number("worlds[0]/candidate/state")), "a switch past the recording's end leaves no pending plan");
        Assert.True(h.Log.Any(l => l.Contains("refused prepare NOD13", StringComparison.Ordinal)), "the release has a refusal");
    }

    [Law("node/retirement-limit")]
    public static void RetirementLimit() => Retire(simultaneous: true, stopWatching: false);

    [Law("node/retirement-order")]
    public static void RetirementOrder() => Retire(simultaneous: false, stopWatching: false);

    [Law("node/retirement-unwatch")]
    public static void RetirementUnwatch() => Retire(simultaneous: false, stopWatching: true);

    // The two later worlds have frames in flight. An offer for the first world must resume as soon as one
    // frame releases its old plan, even if that world comes last in the worker's traversal.
    static void Retire(bool simultaneous, bool stopWatching) {
        using var h = Host();
        var worlds = Enumerable.Range(0, 3).Select(i => Digest.Of([(byte)i])).Order().Select(id => Recorded(h, id, 16)).ToArray();
        var peak = 0;
        var last = 0UL;
        var released = false;
        h.Between = () => {
            var tick = h.Number("worlds[0]/tick");
            if (tick == last) {
                return;
            }
            last = tick;
            var retiring = Enumerable.Range(0, 3).Where(i => h.Number($"worlds[{i}]/generations[0]/state") == 3).ToList();
            peak = Math.Max(peak, retiring.Count);
            switch (tick) {
                case 2:
                    for (var i = simultaneous ? 0 : 1; i < 3; i++) {
                        h.Call(Scheduler, "watch", h.Block, i, 1);
                        Offer(h, i, Next, 5);
                    }
                    break;
                case 7 when !simultaneous:
                    Offer(h, 0, Next, 10);
                    break;
                case 9:
                    var world = retiring.Last();
                    if (stopWatching) {
                        h.Call(Scheduler, "watch", h.Block, world, 0);
                    } else {
                        using var scene = new Room(40);
                        var number = h.Call(Scheduler, "scene", h.Block, world, scene);
                        h.Call(Scheduler, "drawn", h.Table, h.Block, world, (long)number);
                    }
                    released = true;
                    break;
            }
        };
        h.Start(Boot(worlds));
        h.Settle();
        Stop(h);
        Assert.True(released, "a frame released its old plan");
        Assert.Equal((int)Product.Plan.Budget.MaxRetiring, peak, "retiring generations never exceed the node plan's limit");
        for (var i = 0; i < worlds.Length; i++) {
            var switched = Enumerable.Range(1, 16).Where(t => TickInput.Decode(h.Sealed(i, (ulong)t)).Switch == Next).ToArray();
            Assert.True(switched.Length == 1 && switched[0] is 5 or 10, $"world {i} switches at its named tick or the first one after a frame leaves, got [{string.Join(", ", switched)}]");
        }
    }

    // Delay the candidate's actual fetch on the host clock while tick four passes on the tick thread.
    [Law("node/replay-late-fetch")]
    public static unsafe void ReplayLateFetch() {
        const string source = """
            module Probe
            cell original
            foreign puck {
              fn fetch(name: ptr) -> u32
              fn pause(word: ptr, expected: u32, ns: u64) -> u32
            }
            export fn install(fetch_entry: ptr, wait_entry: ptr, plan: ptr) {
              store(ptr, address(original), fetch_entry)
              store(ptr, address(original) + 8, wait_entry)
              store(ptr, address(original) + 16, plan)
            }
            export fn delayed(name: ptr) -> u32 {
              let plan = load(ptr, address(original) + 16)
              var asked = true
              for i in 0..32 { if load(u8, name + i) != load(u8, plan + i) { asked = false } }
              if asked {
                let result = pause(load(ptr, address(original) + 8), address(original) + 24, 0, 120000000)
              }
              return fetch(load(ptr, address(original)), name)
            }
            """;
        using var probe = new MappedModules(new Session().Compile([new Source("slow.puck", source)], false), "Probe");
        using var h = Host();
        using var name = new Room(Next.Bytes.ToArray());
        nint* Entry(string key) => (nint*)(h.Table + HostTable.Offset(HostTable.Entries.ToList().FindIndex(e => e.Name == key)));
        probe.Call("Probe", "install", *Entry("fetch"), *Entry("wait"), name);
        *Entry("fetch") = probe.Address("Probe", "delayed");
        h.Start(Boot(Recorded(h, Slice.World, 15) with { Switches = new[] { new BootSwitch(4, Next) } }));
        h.Settle();
        Stop(h);
        Assert.Equal(15UL, h.Number("worlds[0]/tick"), "the worker never delays the ticks");
        Assert.True(Enumerable.Range(1, 15).All(t => TickInput.Decode(h.Sealed(0, (ulong)t)).Switch is null), "the late plan never runs");
        Assert.True(h.Log.Any(l => l.Contains("refused prepare NOD15", StringComparison.Ordinal)), "the late plan has a refusal");
        Assert.Equal((1, 3, 0UL), (h.Mapped, h.Views, h.Number("worlds[0]/reserved")), "the late plan gives back its resources");
        Assert.Equal(Digest.Zero, h.Digest("worlds[0]/prepared"), "a plan fetched after its deadline never acknowledges ready");
    }
}
