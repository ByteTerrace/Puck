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
    static readonly Source[] FaultGroup = [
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
            export state { flour: u32 = 0 weights: [u32; sacks] = 0 }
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
              budget { cpu 1 MiB, gpu 1 MiB }
            }
            """),
        new("shop.puck", """
            module Shop
            input flour: u32?
            state { seen: u32 = 0 empty: u32 = 0 }
            tick { if let now = flour { seen = now } else { empty = wrap(empty + 1) } }

            world shop {
              rate 60
              port flour from mill.flour
              Shop(flour = flour)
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
        store.Put(player.Node.Products);
        store.Put(group.Products);
        var node = player.Node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux")).Plan;
        LocalPlayer.Install(store.Path, node, [.. group.Worlds.Select(w => w.Plan)], new InstallRecord {
            Active = Digest.Of(File.ReadAllBytes(player.Launcher)), Worlds = group.Worlds.Select(w => new InstallRecord.World(LocalPlayer.IdentityOf(w.World, "1"))).ToArray()
        });
        var ran = StubLaws.RunProgram(player.Launcher, "run", store.Path, "--ticks", $"{ticks}", "--cores", $"{cores}");
        var ended = new Dictionary<string, Ended>(StringComparer.Ordinal);
        foreach (var world in InstallRecord.Of(store.Path).Worlds) {
            if (world.Newer == default) continue;
            var at = Checkpoint.Decode(store.Get(world.Newer));
            var plan = group.Worlds.Single(w => w.World == world.Of.Family).Plan;
            ended.Add(world.Of.Family, new(at, StateHash.Compute(world.Of.World, at.Tick, plan.SimPlan, PlaySnapshot.Arena(at, store.Get(at.Snapshot))) == at.State));
        }
        return (ended, ran);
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

    /// <summary>
    /// Checks that a world with a fault in its code stops after its last completed tick, and that the other worlds of its node complete every tick, on one core and on eight. The
    /// fault is a loop at its iteration limit or an exception of the processor.
    /// </summary>
    public static void OwnFault() {
        const uint cores = 8;
        // Helpers that are late with some ranges still write when the caller has met the fault.
        static Source Late(Source s) => Player.Replacing("team.puck", "    let left = Faults.run(", "    if place > 0 and from / max(l.grain, 1) % 8 == 5 { Os.sleep_ms(milliseconds = 1) }\n    let left = Faults.run(")(s);
        static Task<Player> Built(string name, (string Path, string From, string To)? edit = null) =>
            Task.Run(() => Player.Build(name, s => edit is var (path, from, to) ? Player.Replacing(path, from, to)(Late(s)) : Late(s)));
        const string Restoring = "    restore_states(host = host, node = &node, w = &w)\n";
        var (making, wild) = (Built("fault-player"), Built("fault-wild", ("scheduler.puck", Restoring, "    store(u8, address(arena(g = &node.worlds[0].generations[node.worlds[0].current])) + 70, 9)\n" + Restoring)));
        var unrestored = Built("fault-unrestored", ("scheduler.puck", Restoring, ""));
        var unwaited = Built("fault-unwaited", ("team.puck", "add(u32, address(inside), 0) != 0 unbounded", "add(u32, address(inside), 0) == 77 unbounded"));

        var group = Group.Of(FaultGroup);
        var player = making.Result;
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
        const string Limit = "stopped after tick 100, because the next one failed: Mill.tick loop 2 reached its iteration limit";
        foreach (var (what, with, worlds, many, says) in new[] {
            ("a loop at its iteration limit on one core", player, group, 1u, Limit), ("a loop at its iteration limit on eight cores", player, group, cores, Limit),
            // mov eax, [0]
            ("a memory access", player, WithExceptionInMill(group, [0x8B, 0x04, 0x25, 0, 0, 0, 0]), cores, "failed: an access to memory at address 0x0000000000000000,"),
            // xor ecx, ecx; div ecx
            ("a division by zero", player, WithExceptionInMill(group, [0x31, 0xC9, 0xF7, 0xF1, 0x90, 0x90, 0x90]), cores, "failed: a division by zero"),
            ("a write to the state of another world", wild.Result, group, cores, "world door a583373d: NOD31 its state was restored: the code of world mill wrote to it"),
        }) {
            if (Wrong(with, worlds, many, says) is { } wrong) throw new LawFailure($"{what}: {wrong}");
        }
        // A fault in the first tick leaves the state of a new world, which has nothing to save.
        var early = Group.Of([.. FaultGroup.Select(s => s.Path == "mill.puck" ? new Source(s.Path, s.Text.Replace("people else { return }", "people else 100", StringComparison.Ordinal)) : s)]);
        var (first, said) = PlayGroup(player, early, FaultRunTicks, cores);
        Assert.True(first.Keys.Order(StringComparer.Ordinal).SequenceEqual(["door", "shop"]) && said.Output.Contains("mill 6de18cba: stopped after tick 0,", StringComparison.Ordinal) && !said.Output.Contains("NOD31", StringComparison.Ordinal), $"a fault in the first tick:\n{said.Output}");
        // Injected faults: the state is not restored, and the caller of a loop does not wait for the ranges of its helpers. Which ranges a helper has when the fault is met
        // differs from run to run.
        foreach (var (what, broken) in new[] { ("a state that is not restored", unrestored.Result), ("a caller that does not wait for its helpers", unwaited.Result) }) {
            var noticed = Enumerable.Range(0, 8).Select(_ => Wrong(broken, group, cores, Limit)).FirstOrDefault(x => x is not null);
            Assert.True(noticed is not null, $"{what} was not noticed in 8 runs");
            Console.WriteLine($"node/own-fault: injected fault noticed, {what}: {noticed!.Split('\n')[0]}");
        }
        Console.WriteLine($"node/own-fault: `mill` stops after tick {LastGoodTick} for an iteration limit, a memory access and a division, and `door` and `shop` complete {FaultRunTicks} ticks");
    }
}
