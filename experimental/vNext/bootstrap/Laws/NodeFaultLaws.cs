using System.Buffers.Binary;
using Puck.Compiler;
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
        /// <summary>Builds both from this checkout.</summary>
        public static Player Build() {
            var node = LocalPlayer.Node(Paths.Root, headless: true);
            Assert.True(node.Succeeded, $"the node is refused:\n{string.Join('\n', node.Diagnostics)}");
            var launcher = Path.Combine(Scratch.Fresh("player"), OperatingSystem.IsWindows() ? "puck.exe" : "puck");
            List<Source> sources = [.. Players.StubSources(Paths.Root).Select(f => Files.Read(Paths.Root, f))];
            Assert.Equal(0, Compiler.Program.Link(sources, OperatingSystem.IsWindows() ? ExecutablePlatform.Windows : ExecutablePlatform.Linux, false, [], launcher), "exit code of the build of the launcher");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return new(launcher, node);
        }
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
    static uint SavedField(StoreDirectory store, Group group, string world, string field) =>
        SavedField(store, InstallRecord.Of(store.Path).Worlds.Single(w => w.Of.Family == world), group.Worlds.Single(w => w.World == world), field);

    /// <summary>Returns the field from the newest save of a world that runs the plan of <paramref name="product"/>.</summary>
    static uint SavedField(StoreDirectory store, InstallRecord.World world, WorldProduct product, string field) {
        var at = Checkpoint.Decode(store.Get(world.Newer));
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
        WorldProduct[] worlds = [.. group.Worlds.Select(w => w.World == "mill" ? w with { Plan = (w.Plan with { Code = w.Plan.Code.Select(Changed).ToArray() }).Read() } : w)];
        return new(worlds, group.Products.Concat(images).DistinctBy(p => p.Key).ToDictionary());
    }

    const uint ManyCores = 8;

    /// <summary>
    /// Checks that a world with a fault in its code stops after its last completed tick, and that the other worlds of its node complete every tick, on one core and on eight. The
    /// fault is a loop at its iteration limit or an exception of the processor.
    /// </summary>
    public static void OwnFault() {
        var group = Group.Of(FaultGroup);
        var player = Player.Build();
        var good = PlayGroup(player, group, LastGoodTick, 1);
        Assert.Equal(0, good.Ran.Exit, $"exit code of a run without a fault:\n{good.Ran.Output}");

        // Returns what differs from three worlds of which only `mill` stops, or null.
        string? Wrong(Group group, string says) {
            var (worlds, ran) = PlayGroup(player, group, FaultRunTicks, ManyCores);
            if (ran.Exit != 0) return $"exit code {ran.Exit}:\n{ran.Output}";
            foreach (var name in new[] { "door", "shop" }) {
                if (worlds.GetValueOrDefault(name) is not { Whole: true, At.Tick: FaultRunTicks }) return $"`{name}` must complete {FaultRunTicks} ticks, and has {worlds.GetValueOrDefault(name)?.ToString() ?? "no save"}:\n{ran.Output}";
            }
            // The hash of the state includes the code of the plan, so compare the snapshots.
            if (worlds.GetValueOrDefault("mill") is not { Whole: true } mill || (mill.At.Tick, mill.At.Snapshot) != (LastGoodTick, good.Worlds["mill"].At.Snapshot)) return $"`mill` must be saved with {good.Worlds["mill"]}, and has {worlds.GetValueOrDefault("mill")?.ToString() ?? "no save"}:\n{ran.Output}";
            return ran.Output.Contains(says, StringComparison.Ordinal) ? null : $"the log does not say `{says}`:\n{ran.Output}";
        }
        const string Limit = " failed: Mill.tick loop 2 reached its iteration limit";
        foreach (var (what, worlds, says) in new[] {
            ("a loop at its iteration limit", group, Limit),
            // mov eax, [0]
            ("a memory access", WithExceptionInMill(group, [0x8B, 0x04, 0x25, 0, 0, 0, 0]), " failed: an access to memory at address 0x0000000000000000,"),
            // xor ecx, ecx; div ecx
            ("a division by zero", WithExceptionInMill(group, [0x31, 0xC9, 0xF7, 0xF1, 0x90, 0x90, 0x90]), " failed: a division by zero"),
        }) {
            if (Wrong(worlds, says) is { } wrong) throw new LawFailure($"{what}: {wrong}");
        }
        // A fault in the first tick leaves the state of a new world, which has nothing to save.
        var early = Group.Of([.. FaultGroup.Select(s => s.Path == "mill.puck" ? new Source(s.Path, s.Text.Replace("people else { return }", "people else 100", StringComparison.Ordinal)) : s)]);
        var (first, said) = PlayGroup(player, early, FaultRunTicks, ManyCores);
        Assert.True(first.Keys.Order(StringComparer.Ordinal).SequenceEqual(["door", "shop"]) && said.Output.Contains("mill 6de18cba: stopped after tick 0:", StringComparison.Ordinal) && !said.Output.Contains("NOD31", StringComparison.Ordinal), $"a fault in the first tick:\n{said.Output}");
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
        Identity[] worlds = [.. FaultGroup.Select(f => LocalPlayer.IdentityOf(f.Path[..^".puck".Length], "1")),
            .. Enumerable.Range(0, 100 - FaultGroup.Length).Select(_ => LocalPlayer.IdentityOf("room", $"{rng.NextInt64():x16}"))];
        string[] Ends(uint cores) {
            using var store = new StoreDirectory();
            Installed(store, player, group, worlds);
            var ran = StubLaws.RunProgram(player.Launcher, "run", store.Path, "--ticks", $"{FaultRunTicks}", "--cores", $"{cores}");
            Assert.Equal(0, ran.Exit, $"exit code of {worlds.Length} worlds on {cores} cores:\n{ran.Output}");
            return [.. InstallRecord.Of(store.Path).Worlds.Select(w => w.Newer.IsZero ? $"{w.Of.Family}: no save" : $"{w.Of.Family}: {Checkpoint.Decode(store.Get(w.Newer)) switch { var at => $"tick {at.Tick}, state {at.State}, chain {at.Chain}" }}")];
        }
        var (one, many) = (Ends(1), Ends(ManyCores));
        Assert.Equal(string.Join('\n', one), string.Join('\n', many), $"the ends of a hundred worlds on one core, and on {ManyCores}");
        Assert.True(one.All(l => l.Contains($": tick {(l.StartsWith("mill:", StringComparison.Ordinal) ? LastGoodTick : FaultRunTicks)},", StringComparison.Ordinal)), $"of a hundred worlds only `mill` may stop:\n{string.Join('\n', one)}");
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
            var end = Checkpoint.Decode(store.Get(InstallRecord.Of(store.Path).Worlds.Single(w => w.Of.Family == "mill").Newer));
            Line(replay, $"tick {end.Tick} chain {end.Chain} state {end.State}");
        }
        Console.WriteLine($"node/edit-that-fails: a `migrate` with a fault is refused, and a world whose first tick on a plan fails goes back to its last one");
    }
}
