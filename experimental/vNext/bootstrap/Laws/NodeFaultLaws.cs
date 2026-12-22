using System.Buffers.Binary;
using Puck.Compiler;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

public static unsafe partial class NodeLaws {
    /// <summary>The last tick that <c>mill</c> completes: in the next one the door has counted one person more than its loop allows.</summary>
    const ulong LastGoodTick = 100;
    /// <summary>Ticks of a run in which <c>mill</c> stops halfway.</summary>
    const ulong FaultRunTicks = 2 * LastGoodTick;

    /// <summary>
    /// Three worlds in the order in which they tick. <c>mill</c> writes to its state, then runs a loop long enough for several cores, and exceeds an iteration
    /// limit in the middle of that loop while other iterations write.
    /// </summary>
    internal static readonly Source[] FaultGroup = [
        new("door.puck", """
            module Door
            state { people: u32 = 0 }
            tick { people = wrap(people + 1) }

            world door {
              rate 60
              Door()
              export people = Door.people
              budget { cpu 1 MiB, gpu 1 MiB }
            }
            """.ReplaceLineEndings("\n").Replace("\nstate {", "\nexport state {", StringComparison.Ordinal)),
        new("mill.puck", $$"""
            module Mill
            const sacks = 8192
            const crowded = 5000        // the sack whose work grows with the people at the door
            const usual_work: u32 = 40
            input people: u32?
            export state { flour: u32 = 0 taken: u32 = 0 weights: [u32; sacks] = 0 }

            /// Hands out one sack.
            export fn take(own: &State, who: asker in 0..4, wants: u32) -> u32 {
              own.taken = wrap(own.taken + wants)
              return own.taken
            }

            tick {
              let near = people else { return }
              flour = wrap(flour + 1)
              for i in 0..sacks {
                let work = if i == crowded then near else usual_work
                var done: u32 = 0
                var weight = wrap(weights[i] + i)
                while done < work bound {{LastGoodTick - 1}} {
                  weight = wrap(weight * 1664525 + 1013904223)
                  done = wrap(done + 1)
                }
                weights[i] = weight
              }
            }

            world mill {
              rate 60
              port people from door.people
              Mill(people = people)
              export flour = Mill.flour
              export take = Mill.take
              budget { cpu 1 MiB, gpu 1 MiB }
            }
            """),
        new("shop.puck", """
            module Shop
            import Mill
            input flour: u32?
            input sack: Mill.take
            state { seen: u32 = 0 empty: u32 = 0 sacks: u32 = 0 }
            tick {
              if let now = flour { seen = now } else { empty = wrap(empty + 1) }
              if let _ = sack.answer { sacks = wrap(sacks + 1) }
              let _ = sack.ask(wants = 1)
            }

            world shop {
              rate 60
              port flour from mill.flour
              port sack from mill.take
              Shop(flour = flour, sack = sack)
              budget { cpu 1 MiB, gpu 1 MiB }
            }
            """),
    ];

    /// <summary>A launcher and a node to play a group of worlds with, as programs of their own.</summary>
    sealed record Player(string Launcher, Compiled Node) {
        /// <summary>Builds both from this checkout, with <paramref name="edit"/> applied to each source file.</summary>
        public static Player Build(string name, Func<Source, Source>? edit = null) {
            var node = LocalPlayer.Node(Paths.Root, headless: true, edit);
            Assert.True(node.Succeeded, $"{name}: the node is refused:\n{string.Join('\n', node.Diagnostics)}");
            var launcher = Path.Combine(Scratch.Fresh(name), OperatingSystem.IsWindows() ? "puck.exe" : "puck");
            List<Source> sources = [.. LocalPlayer.StubSources(Paths.Root).Select(f => Files.Read(Paths.Root, f)).Select(s => edit?.Invoke(s) ?? s)];
            Assert.Equal(0, Compiler.Program.Link(sources, OperatingSystem.IsWindows() ? ExecutablePlatform.Windows : ExecutablePlatform.Linux, PeSubsystem.WindowsConsole, [], launcher, null), $"{name}: exit code of the link");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return new(launcher, node);
        }

        /// <summary>Replaces text that occurs once in the file at <paramref name="path"/>, for a build with an injected fault.</summary>
        public static Func<Source, Source> Replacing(string path, string from, string to) => s => {
            if (!s.Path.EndsWith(path, StringComparison.Ordinal)) return s;
            Assert.Equal(2, s.Text.Split(from).Length, $"expected `{from}` once in {path}");
            return new Source(s.Path, s.Text.Replace(from, to, StringComparison.Ordinal));
        };
    }

    /// <summary>Worlds that one node plays together, and the files that their plans name.</summary>
    sealed record Group(WorldProduct[] Worlds, Dictionary<Digest, byte[]> Products) {
        public static Group Of(Source[] sources) {
            var c = new Session().Compile(sources, true);
            Assert.True(c.Succeeded, $"the group is refused:\n{string.Join('\n', c.Diagnostics)}");
            return new([.. c.Worlds], c.Products.DistinctBy(p => p.Key).ToDictionary());
        }
    }

    /// <summary>The save that a world has at the end of a run.</summary>
    sealed record Ended(Checkpoint At, bool Whole) {
        public override string ToString() => $"tick {At.Tick}, state {At.State}, chain {At.Chain}{(Whole ? "" : ", and a snapshot that does not match this state")}";
    }

    /// <summary>Plays the worlds of <paramref name="group"/> from their first tick with the launcher in a process of its own.</summary>
    static (Dictionary<string, Ended> Worlds, StubLaws.Ran Ran) PlayGroup(Player player, Group group, ulong ticks, uint cores) {
        using var store = new StoreDirectory();
        Installed(store, player, group);
        var ran = StubLaws.RunProgram(player.Launcher, "run", store.Path, "--ticks", $"{ticks}", "--cores", $"{cores}");
        return (Saved(store, group), ran);
    }

    static void Installed(StoreDirectory store, Player player, Group group) => Installed(store, player, group, group.Worlds.Select(w => LocalPlayer.IdentityOf(w.World, "1")));

    static void Installed(StoreDirectory store, Player player, Group group, IEnumerable<Identity> worlds) {
        store.Put(player.Node.Products);
        store.Put(group.Products);
        var node = player.Node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux")).Plan;
        LocalPlayer.Install(store.Path, node, [.. group.Worlds.Select(w => w.Plan)], new InstallRecord {
            Active = Digest.Of(File.ReadAllBytes(player.Launcher)), Worlds = worlds.Select(w => new InstallRecord.World(w)).ToArray()
        });
    }

    /// <summary>Returns the newest save of each world that has one.</summary>
    static Dictionary<string, Ended> Saved(StoreDirectory store, Group group) {
        var ended = new Dictionary<string, Ended>(StringComparer.Ordinal);
        foreach (var world in InstallRecord.Of(store.Path).Worlds) {
            if (world.Newer == default) continue;
            var at = Checkpoint.Decode(store.Get(world.Newer));
            var plan = group.Worlds.Single(w => w.World == world.Of.Family).Plan;
            ended.Add(world.Of.Family, new(at, StateHash.Compute(world.Of.World, at.Tick, plan.SimPlan, PlaySnapshot.Arena(at, store.Get(at.Snapshot))) == at.State));
        }
        return ended;
    }

    /// <summary>Returns a <c>u32</c> field, such as <c>Shop.seen</c>, from the newest save of <paramref name="world"/>.</summary>
    static uint SavedField(StoreDirectory store, Group group, string world, string field) {
        var at = Checkpoint.Decode(store.Get(InstallRecord.Of(store.Path).Worlds.Single(w => w.Of.Family == world).Newer));
        var product = group.Worlds.Single(w => w.World == world);
        var block = product.Plan.Blocks.Single(b => b.Key == field.Split('.')[0]);
        var offset = (int)block.Offset + product.Layouts[block.Layout].Locate(field.Split('.')[1]).Offset;
        return BinaryPrimitives.ReadUInt32LittleEndian(PlaySnapshot.Arena(at, store.Get(at.Snapshot))[offset..]);
    }

    /// <summary>Returns <paramref name="group"/> with other code in <c>mill</c> where a loop has reached its iteration limit: seven bytes in place of <c>ud1 eax, [rip + text]</c>.</summary>
    static Group WithExceptionInMill(Group group, byte[] code) {
        var images = new Dictionary<Digest, byte[]>();
        CodeEntry Changed(CodeEntry entry) {
            Digest With(Digest image) {
                var bytes = (byte[])group.Products[image].Clone();
                var found = 0;
                for (var at = 0; at + code.Length <= bytes.Length; at++) {
                    if (!bytes.AsSpan(at, 3).SequenceEqual((ReadOnlySpan<byte>)[0x0F, 0xB9, 0x05])) continue;
                    code.CopyTo(bytes, at);
                    found++;
                }
                Assert.True(found > 0, "the code of `mill` has no iteration limit");
                images[Digest.Of(bytes)] = bytes;
                return Digest.Of(bytes);
            }
            return entry with { Images = entry.Images.Select(i => i with { Image = With(i.Image) }).ToArray() };
        }
        WorldProduct[] worlds = [.. group.Worlds.Select(w => w.World == "mill" ? w with { Plan = w.Plan with { Code = w.Plan.Code.Select(Changed).ToArray() } } : w)];
        return new(worlds, group.Products.Concat(images).DistinctBy(p => p.Key).ToDictionary());
    }

    const uint ManyCores = 8;

    /// <summary>Builds a player whose helpers are late with some ranges of a loop, so that they still write when the caller has met the fault, and with <paramref name="edit"/> as an injected fault.</summary>
    static Task<Player> FaultPlayerWith(string name, (string Path, string From, string To)? edit = null) => Task.Run(() => Player.Build(name, s => {
        s = Player.Replacing("team.puck", "    let left = Faults.run(", "    if place > 0 and from / max(l.grain, 1) % 8 == 5 { Os.sleep_ms(milliseconds = 1) }\n    let left = Faults.run(")(s);
        return edit is var (path, from, to) ? Player.Replacing(path, from, to)(s) : s;
    }));

    static Task<Player>? faultPlayer;
    static readonly Lock building = new();

    /// <summary>The player that these laws share. One whose build ran out of memory beside other laws is built again, as the run gives such a law alone.</summary>
    static Player FaultPlayer() {
        Task<Player> made;
        lock (building) made = faultPlayer is null or { IsFaulted: true } ? faultPlayer = FaultPlayerWith("fault-player") : faultPlayer;
        return made.Result;
    }

    /// <summary>
    /// Checks that a world with a fault in its code stops after its last completed tick, and that the other worlds of its node complete every tick, on one core and on eight. The
    /// fault is a loop at its iteration limit or an exception of the processor.
    /// </summary>
    public static void OwnFault() {
        // The call after a tick, and not the one after a `migrate`.
        const string Restoring = "  restore_states(host = host, node = &node, w = &w)\n  keep_failed(r = &w.kept, t = t)\n";
        var wild = FaultPlayerWith("fault-wild", ("scheduler.puck", Restoring, "  store(u8, address(arena(g = &node.worlds[0].generations[node.worlds[0].current])) + 70, 9)\n" + Restoring));
        var unrestored = FaultPlayerWith("fault-unrestored", ("scheduler.puck", Restoring, "  keep_failed(r = &w.kept, t = t)\n"));
        var unwaited = FaultPlayerWith("fault-unwaited", ("team.puck", "atomic_add(u32, address(inside), 0) != 0 unbounded", "atomic_add(u32, address(inside), 0) == 77 unbounded"));

        var group = Group.Of(FaultGroup);
        var player = FaultPlayer();
        var good = PlayGroup(player, group, LastGoodTick, 1);
        Assert.Equal(0, good.Ran.Exit, $"exit code of a run without a fault:\n{good.Ran.Output}");

        // Returns what differs from three worlds of which only `mill` stops, or null.
        string? Wrong(Player with, Group group, uint cores, string says) {
            var (worlds, ran) = PlayGroup(with, group, FaultRunTicks, cores);
            if (ran.Exit != 0) return $"exit code {ran.Exit}:\n{ran.Output}";
            foreach (var name in new[] { "door", "shop" }) {
                if (worlds.GetValueOrDefault(name) is not { Whole: true, At.Tick: FaultRunTicks }) return $"`{name}` must complete {FaultRunTicks} ticks, and has {worlds.GetValueOrDefault(name)?.ToString() ?? "no save"}:\n{ran.Output}";
            }
            // The hash of the state includes the code of the plan, so compare the snapshots.
            if (worlds.GetValueOrDefault("mill") is not { Whole: true } mill || (mill.At.Tick, mill.At.Snapshot) != (LastGoodTick, good.Worlds["mill"].At.Snapshot)) return $"`mill` must be saved with {good.Worlds["mill"]}, and has {worlds.GetValueOrDefault("mill")?.ToString() ?? "no save"}:\n{ran.Output}";
            return ran.Output.Contains(says, StringComparison.Ordinal) ? null : $"the log does not say `{says}`:\n{ran.Output}";
        }
        const string Limit = " failed: Mill.tick loop 2 reached its iteration limit";
        foreach (var (what, with, worlds, many, says) in new[] {
            ("a loop at its iteration limit on one core", player, group, 1u, Limit), ("a loop at its iteration limit on eight cores", player, group, ManyCores, Limit),
            // mov eax, [0]
            ("a memory access", player, WithExceptionInMill(group, [0x8B, 0x04, 0x25, 0, 0, 0, 0]), ManyCores, " failed: an access to memory at address 0x0000000000000000,"),
            // xor ecx, ecx; div ecx
            ("a division by zero", player, WithExceptionInMill(group, [0x31, 0xC9, 0xF7, 0xF1, 0x90, 0x90, 0x90]), ManyCores, " failed: a division by zero"),
            ("a write to the state of another world", wild.Result, group, ManyCores, "world door a583373d: NOD31 its state was restored: the code of world mill wrote to it"),
        }) {
            if (Wrong(with, worlds, many, says) is { } wrong) throw new LawFailure($"{what}: {wrong}");
        }
        // A fault in the first tick leaves the state of a new world, which has nothing to save.
        var early = Group.Of([.. FaultGroup.Select(s => s.Path == "mill.puck" ? new Source(s.Path, s.Text.Replace("people else { return }", "people else 100", StringComparison.Ordinal)) : s)]);
        var (first, said) = PlayGroup(player, early, FaultRunTicks, ManyCores);
        Assert.True(first.Keys.Order(StringComparer.Ordinal).SequenceEqual(["door", "shop"]) && said.Output.Contains("mill 6de18cba: stopped after tick 0:", StringComparison.Ordinal) && !said.Output.Contains("NOD31", StringComparison.Ordinal), $"a fault in the first tick:\n{said.Output}");
        // Injected faults: the state is not restored, and the caller of a loop does not wait for the ranges of its helpers. Which ranges a helper has when the fault is met
        // differs from run to run.
        foreach (var (what, broken) in new[] { ("a state that is not restored", unrestored.Result), ("a caller that does not wait for its helpers", unwaited.Result) }) {
            var noticed = Enumerable.Range(0, 8).Select(_ => Wrong(broken, group, ManyCores, Limit)).FirstOrDefault(x => x is not null);
            Assert.True(noticed is not null, $"{what} was not noticed in 8 runs");
            Console.WriteLine($"node/own-fault: injected fault noticed, {what}: {noticed!.Split('\n')[0]}");
        }
        Crowd(player, 1);
        Console.WriteLine($"node/own-fault: `mill` stops after tick {LastGoodTick} for an iteration limit, a memory access and a division, and `door` and `shop` complete {FaultRunTicks} ticks");
    }

    /// <summary>
    /// Checks that a hundred worlds in one node end in the same states on one core and on eight, where their ticks run side by side, while one of them faults halfway.
    /// They are the three of <see cref="FaultGroup"/> and rooms of one plan, whose identities and size <paramref name="seed"/> draws. Each room rolls dice of its own, reads
    /// <c>door</c>, and asks <c>mill</c> for one of its four rows.
    /// </summary>
    static void Crowd(Player player, int seed) {
        var rng = new Random(seed);
        var cells = 16 << rng.Next(4);
        var group = Group.Of([.. FaultGroup, new Source("room.puck", $$"""
            module Room
            import Mill
            random dice
            input people: u32?
            input sack: Mill.take
            state { heat: [u32; {{cells}}] = 0 got: u32 = 0 }
            tick {
              let near = people else 0
              for i in 0..{{cells}} { heat[i] = wrap(heat[i] * 31 + near) ^ next_random(dice) }
              if let given = sack.answer { got = wrap(got * 33 + given) }
              let _ = sack.ask(wants = 2)
            }

            world room {
              rate 60
              port people from door.people
              port sack from mill.take
              Room(people = people, sack = sack)
              budget { cpu 1 MiB, gpu 1 MiB }
            }
            """)]);
        // Seals the input of a world as it comes to its turn, when some of the others have ticked already.
        var late = FaultPlayerWith("fault-late", ("scheduler.puck", "  let input = l[0].input\n", "  seal_next(host = host, node = &node, w = &w)\n  let input = l[0].input\n"));
        Identity[] Drawn(int count) => [.. group.Worlds.Where(w => w.World != "room").Select(w => LocalPlayer.IdentityOf(w.World, "1")),
            .. Enumerable.Range(0, count - FaultGroup.Length).Select(_ => LocalPlayer.IdentityOf("room", Convert.ToHexStringLower(rng.GetItems<byte>([.. Enumerable.Range(0, 256).Select(b => (byte)b)], 16))))];
        (string Ends, string Output) Play(Player with, Identity[] worlds, uint cores) {
            using var store = new StoreDirectory();
            Installed(store, with, group, worlds);
            var ran = StubLaws.RunProgram(with.Launcher, "run", store.Path, "--ticks", $"{FaultRunTicks}", "--cores", $"{cores}");
            Assert.Equal(0, ran.Exit, $"exit code of {worlds.Length} worlds on {cores} cores:\n{ran.Output}");
            return (string.Join('\n', InstallRecord.Of(store.Path).Worlds.Select(w => w.Newer.IsZero ? $"{w.Of.Family} {w.Of.Nonce}: no save" : Checkpoint.Decode(store.Get(w.Newer)) is var at
                ? $"{w.Of.Family} {w.Of.Nonce}: tick {at.Tick}, state {at.State}, chain {at.Chain}" : "")), ran.Output);
        }
        foreach (var count in new[] { 4, 25, 100 }) {
            var worlds = Drawn(count);
            var (one, many) = (Play(player, worlds, 1), Play(player, worlds, ManyCores));
            Assert.Equal(one.Ends, many.Ends, $"the ends of {count} worlds on {ManyCores} cores, and on one");
            var lines = one.Ends.Split('\n');
            Assert.True(lines.Length == count && lines.Count(l => l.Contains($": tick {FaultRunTicks},", StringComparison.Ordinal)) == count - 1 && lines.Count(l => l.StartsWith("mill ", StringComparison.Ordinal) && l.Contains($": tick {LastGoodTick},", StringComparison.Ordinal)) == 1, $"of {count} worlds only `mill` may stop:\n{one.Ends}");
            Console.WriteLine($"node/own-fault: {count} worlds, of which `mill` stops, end alike on one core and on {ManyCores}");
            if (count != 100) continue;
            Assert.True(Play(late.Result, worlds, ManyCores).Ends != one.Ends, "worlds that see others of their own instant after its tick were not noticed");
            Console.WriteLine("node/own-fault: injected fault noticed, inputs that are sealed between the ticks of an instant");
        }
    }

    /// <summary>
    /// Checks what the worlds beside a stopped one get from it: nothing on a port that reads its state, the answers that it decided before it stopped, and none after that. Checks
    /// that the recordings of the three worlds replay to the same saves on other cores and with other code, with and without each other.
    /// </summary>
    public static void StoppedWorld() {
        // Injected fault: a port keeps the last value of a world that has stopped.
        var keeping = FaultPlayerWith("fault-keeping", ("scheduler.puck", "} else if not is_absent(node = &node, port = &ports[i]) {", "} else {"));
        var group = Group.Of(FaultGroup);
        using var store = new StoreDirectory();
        // Records a run and returns the first field that has another value than expected, or null.
        (string? Wrong, StubLaws.Ran Ran) Recorded(StoreDirectory store, Player with) {
            Installed(store, with, group);
            var ran = StubLaws.RunProgram(with.Launcher, "run", store.Path, "--record", "--ticks", $"{FaultRunTicks}", "--cores", "1");
            Assert.Equal(0, ran.Exit, $"exit code of the recorded run:\n{ran.Output}");
            // `shop` asks in every odd tick, and gets the answer two ticks later.
            foreach (var (world, field, expected) in new (string, string, ulong)[] {
                ("door", "Door.people", FaultRunTicks), ("mill", "Mill.flour", LastGoodTick - 1), ("mill", "Mill.taken", LastGoodTick / 2),
                ("shop", "Shop.seen", LastGoodTick - 1), ("shop", "Shop.sacks", LastGoodTick / 2),
                // The first tick, and all after the one in which `shop` read the last value.
                ("shop", "Shop.empty", 1 + FaultRunTicks - (LastGoodTick + 1)),
            }) {
                if (SavedField(store, group, world, field) is var value && value != expected) return ($"`{field}` is {value} and not {expected}:\n{ran.Output}", ran);
            }
            return (null, ran);
        }
        var player = FaultPlayer();
        var (wrong, live) = Recorded(store, player);
        if (wrong is not null) throw new LawFailure(wrong);

        static string[] Lines(string output, string about) => [.. output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Contains(about, StringComparison.Ordinal))];
        var (saves, stop) = (Lines(live.Output, ": checkpoint "), Lines(live.Output, ": stopped after tick ").Single());
        var tapes = Lines(live.Output, ": recorded ").ToDictionary(l => l.Split(' ')[1], l => System.Text.RegularExpressions.Regex.Match(l, "recorded ([0-9]+) ticks as ([0-9a-f]{64})").Groups);
        Assert.Equal($"{LastGoodTick + 1}", tapes["mill"][1].Value, "ticks in the recording of `mill`, of which the last one failed");
        var tape = store.Get(Digest.Parse(tapes["mill"][2].Value, "LAW", "recording"));
        var read = Recording.Decode(tape);
        Assert.True(read.Inputs[^1].Failed && !read.Inputs[^2].Failed && read.Encode().AsSpan().SequenceEqual(tape), "the recording of `mill` must say that only its last tick failed");
        var sources = Scratch.Fresh("stopped-world");
        foreach (var s in FaultGroup) File.WriteAllText(Path.Combine(sources, s.Path), s.Text);
        File.WriteAllBytes(Path.Combine(sources, "mill.recording"), tape);
        List<string> why = [];
        Why.SayStop(sources, why.Add, Path.Combine(sources, "mill.recording"), "mill", "out");
        Assert.True(why is [var headline, var place] && headline.StartsWith("World `mill` stopped after tick 100. Tick 101 did not end: a loop in `Mill.tick`", StringComparison.Ordinal) && place.EndsWith("done = 99, work = 100", StringComparison.Ordinal), $"`puckc why` with the recording of `mill`:\n{string.Join('\n', why)}");
        string[] Play(string world) => ["--play", world, tapes[world][2].Value];
        void Replays(string what, string[] played, string[] expected, params string[] args) {
            var ran = StubLaws.RunProgram(player.Launcher, ["run", store.Path, "--ticks", $"{FaultRunTicks}", .. args, .. played.SelectMany(Play)]);
            Assert.Equal(0, ran.Exit, $"{what}: exit code of the replay:\n{ran.Output}");
            foreach (var line in expected) Assert.True(ran.Output.Contains(line, StringComparison.Ordinal), $"{what}: the replay must log `{line}`:\n{string.Join('\n', ran.Output.Split('\n').Where(l => !l.Contains(": tick ", StringComparison.Ordinal)))}");
        }
        Replays("all three on eight cores", ["door", "mill", "shop"], [.. saves, stop], "--cores", $"{ManyCores}");
        Replays("all three with code for every processor", ["door", "mill", "shop"], [.. saves, stop], "--cores", "1", "--end", "low");
        Replays("`shop` without the other recordings", ["shop"], [saves.Single(l => l.StartsWith("world shop ", StringComparison.Ordinal))]);

        // A fault that depends on the machine, such as a memory access, can be missing in the replay. Code without the fault stands for that.
        var other = Group.Of([.. FaultGroup.Select(s => new Source(s.Path, s.Text.Replace($"bound {LastGoodTick - 1}", "bound 100000", StringComparison.Ordinal)))]);
        using (var elsewhere = new StoreDirectory()) {
            Installed(elsewhere, player, other);
            elsewhere.Save(tape);
            var ran = StubLaws.RunProgram(player.Launcher, ["run", elsewhere.Path, "--ticks", $"{FaultRunTicks}", .. Play("mill")]);
            Assert.True(ran.Output.Contains("it failed when it was recorded, and completes here", StringComparison.Ordinal), $"the replay of a tick that failed only in the recording:\n{string.Join('\n', Lines(ran.Output, "world mill ").TakeLast(4))}");
        }
        using (var broken = new StoreDirectory()) {
            var noticed = Recorded(broken, keeping.Result).Wrong;
            Assert.True(noticed is not null, "a port that keeps the last value of a stopped world was not noticed");
            Console.WriteLine($"node/stopped-world: injected fault noticed, a port that keeps the last value: {noticed!.Split('\n')[0]}");
        }
        Console.WriteLine($"node/stopped-world: `shop` reads nothing from `mill` after it stopped, and the recordings replay to the same saves");
    }

    /// <summary>
    /// Checks that an edit of a stopped world, or of a world that it reads, lets it go on from its last completed tick at the same instants as the others, that all worlds were
    /// saved at the stop, and that the recording replays across the edit. Checks how a node ends that has a window, and that others go on.
    /// </summary>
    public static void EditAfterStop() {
        const ulong Edited = LastGoodTick + 60, End = LastGoodTick + 120;
        const int Mill = 1, Active = 2, Stopped = 4;
        static Source[] With(string path, string from, string to) => [.. FaultGroup.Select(s => s.Path == path ? new Source(s.Path, s.Text.Replace(from, to, StringComparison.Ordinal)) : s)];
        foreach (var (what, sources) in new[] {
            ("an edit of the stopped world", With("mill.puck", $"bound {LastGoodTick - 1}", "bound 100000")),
            ("an edit of the world that it reads", With("door.puck", "people = wrap(people + 1)", "people = 7")),
        }) {
            var session = new Session();
            using var store = new StoreDirectory();
            Compiled Compose(Source[] from) {
                var c = session.Compile(from, true);
                Assert.True(c.Succeeded, $"{what}: the group is refused:\n{string.Join('\n', c.Diagnostics)}");
                store.Put(c.Products);
                foreach (var w in c.Worlds) session.Accept(w);
                return c;
            }
            var (before, after) = (Compose(FaultGroup), Compose(sources));
            string[] families = ["door", "mill", "shop"];
            var changed = Array.FindIndex(families, f => before.Worlds.Single(w => w.World == f).Plan.Hash != after.Worlds.Single(w => w.World == f).Plan.Hash);
            var of = families.Select(f => LocalPlayer.IdentityOf(f, "1")).ToArray();
            new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = of.Select(x => new InstallRecord.World(x)).ToArray() }.Write(store.Path);
            using var host = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store, hearsFaults: true);
            ulong Tick(int world) => host.Number($"worlds[{world}]/tick");
            var (saved, offered) = (Array.Empty<Checkpoint>(), false);
            host.Between = () => {
                if (Tick(0) >= End) host.Quit();
                if (Tick(0) < Edited || offered) return;
                offered = true;
                Assert.Equal((LastGoodTick, (ulong)Stopped), (Tick(Mill), host.Number($"worlds[{Mill}]/state")), $"{what}: tick and state of `mill` before the edit");
                saved = [.. InstallRecord.Of(store.Path).Worlds.OrderBy(w => w.Of.Family, StringComparer.Ordinal).Select(w => Checkpoint.Decode(store.Get(w.Newer)))];
                Assert.True(Offer(host, changed, after.Worlds.Single(w => w.World == families[changed]).Plan.Hash, 0), $"{what}: the offer was refused");
            };
            host.Start(Boot([.. of.Select(x => new BootWorld(x, before.Worlds.Single(w => w.World == x.Family).Plan.Hash, default))]) with { Record = true });
            Assert.Equal(0u, host.Finish(), $"{what}: exit code of the node:\n{string.Join('\n', host.Log)}");
            Assert.True(saved.Select(c => c.Tick).SequenceEqual([LastGoodTick + 1, LastGoodTick, LastGoodTick + 1]), $"{what}: all worlds must be saved at the instant of the stop, and are at ticks {string.Join(", ", saved.Select(c => c.Tick))}");

            Digest Tape(string world) => Digest.Parse(host.Log.Single(l => l.StartsWith($"world {world} ", StringComparison.Ordinal) && l.Contains(": recorded ", StringComparison.Ordinal)).Split(' ')[7].TrimEnd(','), "LAW", "recording");
            var (mill, shop) = (Recording.Decode(store.Get(Tape("mill"))), Recording.Decode(store.Get(Tape("shop"))));
            Assert.True(!mill.Inputs.Any(i => i.Failed), $"{what}: the tick that was tried again must replace the one that failed:\n{string.Join('\n', host.Log)}");
            // `shop` is bound to `mill`, then to no world, and then to `mill` again.
            var routes = shop.Inputs.Where(i => i.Routes.Any(r => r.Port == 0)).ToArray();
            Assert.True(routes.Length == 3 && routes[1].Tick == LastGoodTick + 2 && routes[1].Routes[0].World.IsZero, $"{what}: `shop` must lose its port at tick {LastGoodTick + 2}, and changes it at ticks {string.Join(", ", routes.Select(r => r.Tick))}");
            var (back, last) = (routes[2].Tick, (ulong)shop.Inputs.Count);
            // `shop` finds `mill` again at the instant after its first completed tick.
            Assert.Equal(last - back + 2, (ulong)mill.Inputs.Count - LastGoodTick, $"{what}: ticks of `mill` since it went on, one at each instant of `shop`");
            Assert.Equal((uint)(1 + back - routes[1].Tick), SavedField(store, new([.. before.Worlds], []), "shop", "Shop.empty"), $"{what}: ticks in which `shop` had nothing from `mill`");
            // The question that waited is the first one that `mill` decides. From then on `shop` gets an answer in every other tick.
            Assert.Equal(LastGoodTick + 1, mill.Inputs[(int)LastGoodTick].Questions.Single().Number, $"{what}: the question that `mill` decides first");
            Assert.Equal((uint)((LastGoodTick / 2) + ((last - back) / 2) + 1), SavedField(store, new([.. before.Worlds], []), "shop", "Shop.sacks"), $"{what}: answers that `shop` got");

            using var replay = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store, hearsFaults: true);
            replay.Between = () => { if (replay.Number("worlds[0]/state") is not (1 or Active)) replay.Quit(); };
            replay.Start(Boot(new BootWorld(of[Mill], before.Worlds.Single(w => w.World == "mill").Plan.Hash, Tape("mill")) {
                Switches = changed == Mill ? new[] { new BootSwitch(LastGoodTick + 1, after.Worlds.Single(w => w.World == "mill").Plan.Hash) } : Seq<BootSwitch>.Empty,
            }));
            Assert.Equal(0u, replay.Finish(), $"{what}: exit code of the replay:\n{string.Join('\n', replay.Log)}");
            var end = $"checkpoint {InstallRecord.Of(store.Path).Worlds.Single(w => w.Of.Family == "mill").Newer} after tick {mill.Inputs.Count}";
            Assert.True(replay.Log.Any(l => l.EndsWith(end, StringComparison.Ordinal)), $"{what}: the replay of `mill` must reach `{end}`:\n{string.Join('\n', replay.Log.TakeLast(6))}");
        }

        // One world that stops after ten ticks: with a window, without one, and while an author edits it.
        const string Alone = "module Alone\nstate { near: u32 = 0 }\ntick {\n  near = wrap(near + 1)\n  var done: u32 = 0\n  while done < near bound 10 { done = wrap(done + 1) }\n}\nworld alone {\n  rate 60\n  Alone()\n  budget { cpu 1 MiB, gpu 1 MiB }\n}\n";
        foreach (var (what, window, author) in new[] { ("a player", true, false), ("a server", false, false), ("an author", true, true) }) {
            using var store = new StoreDirectory();
            var session = new Session();
            WorldProduct Compose(string text) {
                var c = session.Compile([new Source("alone.puck", text)], true);
                Assert.True(c.Succeeded, string.Join('\n', c.Diagnostics));
                store.Put(c.Products);
                session.Accept(c.Worlds.Single());
                return c.Worlds.Single();
            }
            var (first, mended) = (Compose(Alone), Compose(Alone.Replace("bound 10", "bound 1000", StringComparison.Ordinal)));
            var of = LocalPlayer.IdentityOf("alone", "1");
            void Edit(WorldProduct w) => File.WriteAllText(Path.Combine(store.Path, "edit"), $"alone {w.Plan.Hash}\n");
            new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = new[] { new InstallRecord.World(of) } }.Write(store.Path);
            Edit(first);
            using var host = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store, hearsFaults: true);
            var waited = 0;
            host.Between = () => {
                if (host.Number("worlds[0]/tick") >= 30) host.Quit();
                if (host.Number("worlds[0]/state") != Stopped) return;
                // Without an author nothing wakes the node, so all of its threads wait only once. The player's node ends without being asked to.
                if (!author && !window) host.Quit();
                if (author && ++waited == 20) Edit(mended);
            };
            if (window) host.Call(Entry, "watch", host.Block, 0, 1);
            host.Start(Boot(new BootWorld(of, first.Plan.Hash, default)) with { Follow = author });
            Assert.Equal(window && !author ? 4u : 0u, host.Finish(), $"{what}: exit code of the node:\n{string.Join('\n', host.Log)}");
            Assert.Equal(window && !author, host.Log[^1].StartsWith("NOD32 the game ran into an error", StringComparison.Ordinal), $"{what}: the last line of the log tells the player, and is `{host.Log[^1]}`");
            var tick = Checkpoint.Decode(store.Get(InstallRecord.Of(store.Path).Worlds.Single().Newer)).Tick;
            Assert.True(author ? tick >= 30 : tick == 10, $"{what}: the world is saved after tick {tick}");
        }
        Console.WriteLine($"node/edit-after-stop: `mill` goes on after an edit of its own code and after one of `door`, at the instants of the others");
    }

    /// <summary>
    /// Checks an edit whose <c>migrate</c> has a fault, which is refused while every world ticks on, and an edit whose first tick has one: the world goes back to the plan and the
    /// state that it had before, stops, and goes on with the next edit. A module that the refused edit added begins only then.
    /// </summary>
    public static void EditThatFails() {
        const ulong Offered = 50, Again = 90, End = 130;
        const int Mill = 1, Active = 2, Stopped = 4;
        const string Limit = "bound 99";
        var session = new Session();
        using var store = new StoreDirectory();
        Compiled Compose(string mill, bool accept, params Source[] more) {
            var c = session.Compile([.. FaultGroup.Select(s => s.Path == "mill.puck" ? new Source(s.Path, mill) : s), .. more], true);
            Assert.True(c.Succeeded, $"the group is refused:\n{string.Join('\n', c.Diagnostics)}");
            store.Put(c.Products);
            if (accept) foreach (var w in c.Worlds) session.Accept(w);
            return c;
        }
        static WorldProduct World(Compiled c, string name) => c.Worlds.Single(w => w.World == name);
        var text = FaultGroup.Single(s => s.Path == "mill.puck").Text;
        var bell = new Source("bell.puck", "module Bell\nstate { rung: u32 = 0 }\nbegin { rung = 7 }\n");
        var ringing = text.Replace("  Mill(people = people)\n", "  Mill(people = people)\n  Bell()\n", StringComparison.Ordinal);
        var first = Compose(text.Replace(Limit, "bound 1000", StringComparison.Ordinal), true);
        // `usual_work` is above 30, so every tick with this limit fails.
        var fails = Compose(ringing.Replace(Limit, "bound 30", StringComparison.Ordinal), false, bell);
        var mended = Compose(ringing.Replace(Limit, "bound 1000", StringComparison.Ordinal), false, bell);
        var migrates = Compose(text.Replace(Limit, "bound 1000", StringComparison.Ordinal).Replace("export state { flour: u32 = 0 ", "export state { flour: u32 = 0 counted: u32 = 0 ", StringComparison.Ordinal)
            .Replace("\ntick {\n", "\nmigrate {\n  var done: u32 = 0\n  while done < old.flour bound 9 { done = wrap(done + 1) }\n  counted = done\n}\n\ntick {\n", StringComparison.Ordinal), false);
        string[] families = ["door", "mill", "shop"];
        var of = families.Select(f => LocalPlayer.IdentityOf(f, "1")).ToArray();

        List<string> why = [];
        (NodeHost Host, ulong[] Ticks) Played(params (ulong At, WorldProduct Plan)[] offers) {
            new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = of.Select(x => new InstallRecord.World(x)).ToArray() }.Write(store.Path);
            var host = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store, hearsFaults: true);
            var next = 0;
            host.Between = () => {
                if (host.Number("worlds[0]/tick") >= End) host.Quit();
                if (next == offers.Length || host.Number("worlds[0]/tick") < offers[next].At) return;
                if (next == 1) {
                    Assert.Equal((ulong)Stopped, host.Number($"worlds[{Mill}]/state"), $"state of `mill` before the second edit:\n{string.Join('\n', host.Log)}");
                    // The save is of the plan before, and the failed tick of the refused one, which adds a module.
                    why = Why.Explained(fails, World(fails, "mill"), store.Path, host.Log.Select(Why.Stopped.Read).Single(s => s is not null)!);
                }
                Assert.True(Offer(host, Mill, offers[next++].Plan.Plan.Hash, 0), "the offer was refused");
            };
            host.Start(Boot([.. of.Select(x => new BootWorld(x, World(first, x.Family).Plan.Hash, default))]) with { Record = true });
            Assert.Equal(0u, host.Finish(), $"exit code of the node:\n{string.Join('\n', host.Log)}");
            return (host, [.. InstallRecord.Of(store.Path).Worlds.OrderBy(w => w.Of.Family, StringComparer.Ordinal).Select(w => Checkpoint.Decode(store.Get(w.Newer)).Tick)]);
        }
        static string Line(NodeHost host, string about) => host.Log.FirstOrDefault(l => l.Contains(about, StringComparison.Ordinal)) ?? throw new LawFailure($"the log must say `{about}`:\n{string.Join('\n', host.Log)}");

        var (refusing, ticks) = Played((Offered, World(migrates, "mill")));
        using (refusing) {
            var refused = Line(refusing, $"plan {World(migrates, "mill").Plan.Hash.ToString()[..8]} refused ");
            Assert.True(refused.EndsWith(" its `migrate` failed: Mill.migrate loop 1 reached its iteration limit", StringComparison.Ordinal), $"a `migrate` with a fault is refused with `{refused}`");
            var told = Why.Refused(migrates, "mill", refused[(refused.IndexOf(" failed: ", StringComparison.Ordinal) + " failed: ".Length)..]);
            Assert.True(told is [var headline, var line] && headline.StartsWith("World `mill` keeps the code from before this edit", StringComparison.Ordinal) && line.EndsWith("  while done < old.flour bound 9 { done = wrap(done + 1) }", StringComparison.Ordinal), $"what an author is told:\n{string.Join('\n', told)}");
            Assert.True(ticks.All(t => t == ticks[0]), $"all worlds must complete every tick after a refused edit, and are at {string.Join(", ", ticks)}");
        }

        var (host, ended) = Played((Offered, World(fails, "mill")), (Again, World(mended, "mill")));
        using (host) {
            var stop = Why.Stopped.Read(Line(host, ": stopped after tick "))!;
            Assert.Equal(World(fails, "mill").Plan.Hash.ToString()[..8], stop.Plan, "the plan whose first tick failed");
            Assert.True(why is [_, var place] && place.EndsWith("  while done < work bound 30      done = 30, work = 40", StringComparison.Ordinal), $"what an author is told:\n{string.Join('\n', why)}");
            Line(host, $"plan {stop.Plan} refused {stop.Tick + 1} its first tick failed: Mill.tick loop 2 reached its iteration limit");
            Line(host, $"plan {World(mended, "mill").Plan.Hash.ToString()[..8]} accepted {stop.Tick + 1}");
            Assert.True(ended[0] == ended[2] && ended[Mill] > stop.Tick + 30 && ended[Mill] < ended[0], $"`door` and `shop` must complete every tick, and `mill` go on after tick {stop.Tick}; they are at {string.Join(", ", ended)}");
            var group = new Group([World(mended, "mill")], []);
            Assert.Equal((7u, (uint)ended[Mill] - 1), (SavedField(store, group, "mill", "Bell.rung"), SavedField(store, group, "mill", "Mill.flour")), "what `begin` of the added module wrote, and the ticks of `mill` that found somebody at the door");

            var tape = Digest.Parse(Line(host, "world mill 6de18cba: recorded ").Split(' ')[7].TrimEnd(','), "LAW", "recording");
            using var replay = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store, hearsFaults: true);
            replay.Between = () => { if (replay.Number("worlds[0]/state") is not (1 or Active)) replay.Quit(); };
            replay.Start(Boot(new BootWorld(of[Mill], World(first, "mill").Plan.Hash, tape) { Switches = new[] { new BootSwitch(stop.Tick + 1, World(mended, "mill").Plan.Hash) } }));
            Assert.Equal(0u, replay.Finish(), $"exit code of the replay:\n{string.Join('\n', replay.Log)}");
            Line(replay, $"checkpoint {InstallRecord.Of(store.Path).Worlds.Single(w => w.Of.Family == "mill").Newer} after tick {ended[Mill]}");
        }
        Console.WriteLine($"node/edit-that-fails: a `migrate` with a fault is refused, and a world whose first tick on a plan fails goes back to its last one");
    }
}
