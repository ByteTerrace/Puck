using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Answers questions about the state after a tick by replaying the checked source.</summary>
internal static partial class Why {
    internal static (Module Pir, Dictionary<string, Front.ScriptWait> Waits) ExplainedOf(Compiled made, ModuleProduct product) {
        if (!Both.Mixes || product.Source is not { } source) {
            var symbol = product.Symbol!;
            return (Lowering.Explained(symbol, product.Given), Both.WaitsOf(symbol).ToDictionary(w => w.Name, StringComparer.Ordinal));
        }
        using var only = Both.Only(source, product.Name);
        ModuleInterface[] others = [.. made.Modules.Values.Where(o => o.Name != product.Name).Select(o => o.Interface)];
        string Lend(string[] names) => Bodies.Lent(names, other => made.Modules.GetValueOrDefault(other) is { Travels: true } p ? p.Pir : null);
        var res = Front.Checked(only, others, Lend, asked: Front.Asked.Explained | Front.Asked.Waits, interfaces: made.Interfaces.Values, given: product.Given);
        if ((res.Why is not null || res.Stops.Length > 0) && product.Given is not null) {
            res = Front.Checked(only, others, Lend, asked: Front.Asked.Explained | Front.Asked.Waits | Front.Asked.Unfolded, interfaces: made.Interfaces.Values, given: product.Given);
        }
        if (res.Why is not null || res.Stops.Length > 0) {
            var symbol = product.Symbol!;
            return (Lowering.Explained(symbol, product.Given), Both.WaitsOf(symbol).ToDictionary(w => w.Name, StringComparer.Ordinal));
        }
        var pir = Both.Marked(Pir.Parser.Parse(res.Pir), res.Marks);
        Verifier.Verify(pir);
        return (pir, res.Waits.ToDictionary(w => w.Name, StringComparer.Ordinal));
    }

    static Dictionary<string, Dictionary<string, Front.ScriptWait>> WaitsMap(Compiled made) =>
        made.Modules.Values.Where(m => m.Symbol is not null).ToDictionary(m => m.Name, m => ExplainedOf(made, m).Waits, StringComparer.Ordinal);

    static Compiled Compile(string path) {
        var files = Files.Find([path]);
        var root = Files.Root(files);
        var made = new Session().Compile([.. files.Select(file => Files.Read(root, file))], true);
        if (!made.Succeeded) throw new IOException(string.Join('\n', made.Diagnostics));
        return made;
    }

    static WorldProduct Choose(Compiled made, string? family) {
        if (family == null && made.Worlds.Count == 1) return made.Worlds.Single();
        return made.Worlds.FirstOrDefault(w => w.World == family) ?? throw new IOException(
            made.Worlds.Count == 0 ? "No world found. Give a source directory with a world." :
            $"Choose a world with --world. The sources declare {string.Join(", ", made.Worlds.Select(w => w.World))}.");
    }

    /// <summary>Returns the directory in which <c>puckc run</c> plays the worlds of <paramref name="made"/>.</summary>
    static string StoreOf(Compiled made, string output) => Path.Combine(output, "run", string.Join('+', made.Worlds.Select(w => w.World).Order(StringComparer.Ordinal)));

    static Checkpoint? Save(Compiled made, WorldProduct world, string output, ulong tick, out string root) {
        root = StoreOf(made, output);
        if (!InstallRecord.Files(root).Any(File.Exists)) return null;
        var record = InstallRecord.Of(root);
        var last = LocalPlayer.Last(root, record, world.World);
        if (last is null) return null;
        if (last.Tick > tick) throw new IOException($"The save is at tick {last.Tick}. Give --seed {last.Of.Nonce} or a recording to start earlier.");
        if (last.Plan != world.Plan.Hash)
            throw new IOException($"The save at tick {last.Tick} belongs to another plan. Give the sources at that save. A migration needs its plans and switch tick.");
        if (last.Of != LocalPlayer.RowOf(record, world.World)!.Of)
            throw new IOException("The checkpoint belongs to another world. Restore the save or use --seed.");
        return last;
    }

    internal static void Say(string path, string field, ulong tick, string? seed, bool deeper, string? against, Action<string> say,
        string? tape, string? family, string output) {
        var made = Compile(path);
        var recording = tape is null ? null : Recording.Decode(File.ReadAllBytes(tape));
        var world = Choose(made, family ?? recording?.Of.Family);
        var waits = WaitsMap(made);
        var place = Find(made, world, field, waits);
        if (recording != null && seed != null) throw new IOException("The recording supplies the world identity. Omit --seed.");
        string root = "";
        var saved = seed == null && recording == null ? Save(made, world, output, tick, out root) : null;
        if (saved != null && against != null)
            throw new IOException($"A comparison needs both histories. Give --seed {saved.Of.Nonce} to compare from the start.");
        var identity = saved?.Of ?? recording?.Of ?? LocalPlayer.IdentityOf(world.World, seed ?? "0");
        seed ??= identity.Nonce.TrimEnd('0').PadLeft(1, '0');
        if (saved == null && recording == null && (world.Plan.Ports.Count + world.Plan.Asks.Count + world.Plan.Answers.Count > 0))
            say($"Playing {world.World} without other worlds. Give --recording for delivered samples, questions and answers.");
        var history = new History(made, world, identity, tick, recording);
        if (saved != null) history.Restore(saved, root);
        void Answer(History replay, Location location, ulong when, Compiled? compared = null) {
            location = location.Resolve(replay.Memory);
            if (location.Pool is { Counted: false } pool && !pool.Present(replay.Memory)) {
                var generation = pool.Generation ?? pool.Given(replay.Memory);
                if (generation == 0 || generation > pool.Given(replay.Memory)) {
                    say($"{field} = none after tick {when} (no such member yet)");
                    return;
                }
                var gone = pool with { Generation = generation };
                var removed = replay.Removal(gone);
                var detail = removed == 0 ? $"already gone at the save at tick {saved?.Tick}" : $"gone, removed at tick {removed}";
                say($"{field} = none after tick {when} (member {pool.Place}:{generation} {detail})");
                if (removed != 0) replay.Explain(removed, pool.Word, deeper, say, compared, gone);
                return;
            }
            var (time, offset) = location.Writer(replay.Memory, replay.Last);
            if (location.Script is { } script) {
                var at = location.Offset;
                var since = time > 0 ? $"since tick {time}" : saved != null ? $"already in the save at tick {saved.Tick}" : "never started";
                say($"{field} = {script.Value(replay.Memory, at, when)} after tick {when} (script state here {since})");
                if (script.Wait(replay.Memory, at) is { } wait) {
                    var due = script.Due(replay.Memory, at);
                    var until = ScriptPlace.IsUntil(script.Source, wait);
                    say($"  {ScriptPlace.SiteOf(script.Source, wait, script.Script.Name)}  {(until ? "first check" : "due")} at tick {due}");
                    // An unsuccessful test leaves the deadline and tag untouched. Trace
                    // this tick's decision instead of inferring it from end-of-tick state.
                    if (until && when >= due && when > time && when > (saved?.Tick ?? 0)) {
                        replay.Explain(when, at, deeper, say, compared, waiting: true);
                        return;
                    }
                }
                if (time != 0) replay.Explain(time, at, deeper, say, compared);
                return;
            }
            var value = location.Read(replay.Memory);
            var origin = time > 0 ? $"last written at tick {time}" : saved != null ? $"already in the save at tick {saved.Tick}" : "never written";
            say($"{field} = {value} after tick {when} ({origin})");
            if (time != 0) replay.Explain(time, offset, deeper, say, compared);
        }
        if (against is null) {
            try {
                history.PlayTo(tick);
            } catch (TickFailed f) {
                // Play again from the last point before the failed tick, because the interpreter stopped in the middle.
                history.GoBack(f.Tick);
                foreach (var line in Explained(made, new(world.World, f.Tick - 1, "", $"{f.Cause} ", ""), history)) say(line);
                throw new IOException($"`{field}` has no value after tick {f.Tick}, because that tick did not end. Ask about tick {f.Tick - 1} or an earlier one.");
            }
            Answer(history, place, tick);
            return;
        }

        bool isSeed = against.Length is > 0 and <= 32 && against.All(char.IsAsciiHexDigit);
        var edited = isSeed ? made : Compile(against);
        var other = Choose(edited, world.World);
        if (world.World != other.World) throw new IOException($"Compare two versions of `{world.World}`. The second world is `{other.World}`.");
        var target = Find(edited, other, field, isSeed ? waits : WaitsMap(edited));
        if ((target.Type != place.Type && place.Script?.Member is not (".ticks_left" or ".running")) || target.Script?.Member != place.Script?.Member ||
            (place.Pool?.Counted == true) != (target.Pool?.Counted == true))
            throw new IOException($"The type of `{field}` changed. Select a field with the same type in both worlds.");
        if (isSeed && recording != null) throw new IOException("A recording fixes the seed. Give edited sources to --against.");
        var second = new History(edited, other, isSeed ? LocalPlayer.IdentityOf(other.World, against.ToLowerInvariant()) : identity, tick, recording);

        // A difference can disappear again. Stop at the first unequal pair, even if the final values match.
        for (ulong t = 0; ; t++) {
            history.PlayTo(t);
            second.PlayTo(t);
            if (!place.Same(history.Memory, target, second.Memory, t)) {
                say($"{field} first difference at tick {t}");
                say($"In {path} with seed {seed}");
                Answer(history, place, t, isSeed ? null : edited);
                say(isSeed ? $"With seed {against}" : $"In {against} with seed {seed}");
                Answer(second, target, t, isSeed ? null : made);
                return;
            }
            if (t == tick) break;
        }
        say($"{field} has no difference through tick {tick}.");
    }

    sealed partial record Location(int Offset, LType Type, List<int>? Tags = null, Population? Pool = null) {
        int Size => Pool is { Counted: true } p ? p.Layout.Words * sizeof(ulong) : Measure.Of(Type, LayoutRule.State).Size;
        int Absent(byte[] arena) => Pool?.Present(arena) == false ? Pool.Word : Tags?.FirstOrDefault(at => arena[at] == 0, -1) ?? -1;
        public ReadOnlySpan<byte> Value(byte[] arena) => Absent(arena) >= 0 ? [] : arena.AsSpan(Offset, Size);
        public (ulong Tick, int Offset) Writer(byte[] arena, ulong[] times) {
            if (Absent(arena) is >= 0 and var tag) return (times[tag], tag);
            var latest = Offset;
            var end = Offset + Size;
            for (var at = Offset + 1; at < end; at++)
                if (times[at] > times[latest]) latest = at;
            return (times[latest], latest);
        }

        public string Read(byte[] arena) {
            if (Pool is { Counted: true } pool) return pool.Count(arena).ToString();
            if (Absent(arena) >= 0) return "none";
            string One(Kind kind, int at) => LocalPlayer.Number(kind, arena.AsSpan(at));
            switch (Type) {
                case ScalarType s: return One(s.Kind, Offset);
                case HandleType: return $"{One(Kind.U32, Offset)}:{One(Kind.U32, Offset + sizeof(uint))}";
                case StructType record:
                    var offsets = Measure.Struct(record, LayoutRule.State).Offsets;
                    var members = record.Fields.Select((f, i) => $"{f.Name} = {new Location(Offset + offsets[i], f.Type).Read(arena)}");
                    return $"{{{string.Join(", ", members)}}}";
                case ArrayType a:
                    const int preview = 8;
                    var stride = Stride(a);
                    var values = Enumerable.Range(0, Math.Min(a.Count, preview)).Select(i => new Location(Offset + i * stride, a.Element).Read(arena));
                    return $"[{string.Join(", ", values)}{(a.Count > preview ? ", ..." : "")}]";
                case VecType v:
                    var items = Enumerable.Range(0, v.Count).Select(i => One(v.Element, Offset + i * v.Element.Size));
                    return $"({string.Join(", ", items)})";
                case EnumType e:
                    var tag = One(e.Whole, Offset);
                    var value = e.Values.FirstOrDefault(v => v.Number.ToString() == tag);
                    if (value?.Of is { } payload) {
                        var inside = new Location(Offset + Measure.Named(e, LayoutRule.State).Room, payload);
                        return e.Optional ? inside.Read(arena) : $"{value.Key}({inside.Read(arena)})";
                    }
                    return value?.Key ?? tag;
                default: return Type.ToString()!;
            }
        }
    }

    static int Stride(ArrayType array) {
        var (size, align) = Measure.Of(array.Element, LayoutRule.State);
        return Measure.Round(size, align);
    }

    const string Lanes = "xyzw";

    static Location Find(Compiled made, WorldProduct world, string field, Dictionary<string, Dictionary<string, Front.ScriptWait>> waits) {
        var dot = field.IndexOf('.');
        if (dot <= 0) throw new IOException("Give a field as `instance.field`.");
        var block = world.Plan.Blocks.FirstOrDefault(b => b.Key == field[..dot])
            ?? throw new IOException($"World `{world.World}` has no instance `{field[..dot]}`.");
        LType type = world.Layout(block.Layout).Root;
        int offset = (int)block.Offset;
        List<int>? tags = null;
        Population? population = null;
        for (int at = dot; at < field.Length;) {
            while (type is EnumType { Optional: true } optional) {
                (tags ??= []).Add(offset);
                offset += Measure.Named(optional, LayoutRule.State).Room;
                type = optional.Values[1].Of!;
            }
            var prefix = field[..at];
            if (type is PoolType pool) {
                if (field[at..] == ".count") return new(offset, LType.Of(Kind.U32), Pool: new(pool, offset, -1));
                if (field[at] != '[' || field.IndexOf(']', at + 1) is not (>= 0 and var close))
                    throw new IOException($"Give a member such as `{prefix}[0]`, or ask for `{prefix}.count`.");
                population = Member(world, block, pool, offset, prefix, field[(at + 1)..close]);
                type = pool.Element;
                offset = population.Slot;
                at = close + 1;
                continue;
            }
            if (field[at] == '[') {
                var end = field.IndexOf(']', at + 1);
                if (type is not ArrayType array) throw new IOException($"`{prefix}` is not an array. Remove the index.");
                if (end < 0 || !int.TryParse(field.AsSpan(at + 1, end - at - 1), out var index))
                    throw new IOException($"Give an integer index after `{prefix}`, for example `{prefix}[0]`.");
                if ((uint)index >= array.Count) throw new IOException($"Index `{index}` is outside `{prefix}`. Use `0..{array.Count}`.");
                offset += index * Stride(array);
                type = array.Element;
                at = end + 1;
                continue;
            }
            if (field[at++] != '.') throw new IOException($"Expected a member or index after `{prefix}`.");
            int start = at;
            while (at < field.Length && field[at] is not ('.' or '[')) at++;
            var name = field[start..at];
            if (type is VecType v && name.Length == 1 && Lanes.IndexOf(name[0]) is >= 0 and var lane && lane < v.Count) {
                offset += lane * v.Element.Size;
                type = v.Lane;
            } else if (type is StructType s && Enumerable.Range(0, s.Fields.Count).FirstOrDefault(i => s.Fields[i].Name == name, -1) is >= 0 and var j) {
                offset += Measure.Struct(s, LayoutRule.State).Offsets[j];
                type = s.Fields[j].Type;
                if (type is StructType record && field[at..] is "" or ".running" or ".ticks_left" && ScriptPlace.Named(made, world, block, name, record, waits) is { } script)
                    return new(offset, type) { Script = ScriptPlace.Of(script, world.Made[block.Key].Source!, record) with { Member = field[at..] } };
            } else if (prefix == block.Key && world.Made.GetValueOrDefault(block.Key)?.Symbol?.Passes
                .FirstOrDefault(p => p.Name == name) is { Kernel: { } kernel } pass) {
                var source = kernel.Syntax.Tree.Source;
                var line = source.Position(kernel.Syntax.Span.Start).Line;
                var reads = pass.Samples.Select(s => s.Field).Where(f => f.Of is null && f.Name is not (Scripts.Clock or Scripts.Rows))
                    .Select(f => $"{block.Key}.{f.Name}").Distinct().ToList();
                var hint = reads.Count == 0 ? "" : $" The kernel reads {string.Join(", ", reads)}.";
                throw new IOException($"`{prefix}.{name}` is a compute pass at {Path.GetFileName(source.Path)}:{line}. " +
                    $"Its results belong to a frame and have no value at a simulation tick.{hint}");
            } else {
                IReadOnlyList<Field> own = type is StructType { Fields: var members } ? [.. members] : [];
                var renamed = own.FirstOrDefault(f => f.Key == name || f.Was.Contains(name));
                var other = world.Plan.Blocks.FirstOrDefault(b => world.Layout(b.Layout).Root.Fields.Any(f => f.Name == name));
                var meant = renamed?.Name ?? (other is null ? Nearest.To(name, own.Select(f => f.Name)) : null);
                throw new IOException(renamed is not null ? $"`{prefix}.{name}` is now `{prefix}.{renamed.Name}`."
                    : $"`{prefix}` has no field `{name}`." + (meant is not null ? $" Did you mean `{prefix}.{meant}`?" : other is null ? "" : $" Try `{other.Key}.{name}`."));
            }
        }
        if (type is ArrayType or PoolType) throw new IOException($"Choose an element of `{field}`, for example `{field}[0]`.");
        return new(offset, type, tags, population);
    }

    /// <param name="wide">The type of the number of several words that lies there, and how many of its bytes come before.</param>
    static string Name(Compiled made, WorldProduct world, int offset, bool scalar, Dictionary<string, Dictionary<string, Front.ScriptWait>> waits, out bool kept, out (Kind Kind, int Past)? wide) {
        (kept, wide) = (false, null);
        foreach (var b in world.Plan.Blocks) {
            if (offset < b.Offset || offset >= b.Offset + b.Size) continue;
            var name = b.Key;
            offset -= (int)b.Offset;
            LType type = world.Layout(b.Layout).Root;
            while (true) {
                if (type is StructType s) {
                    var offsets = Measure.Struct(s, LayoutRule.State).Offsets;
                    var j = Array.FindLastIndex(offsets, n => n <= offset);
                    if (j < 0) break;
                    name += "." + s.Fields[j].Name;
                    offset -= offsets[j];
                    type = s.Fields[j].Type;
                    if (type is StructType record && ScriptPlace.Named(made, world, b, s.Fields[j].Name, record, waits) is not null &&
                        offset >= Measure.Struct(record, LayoutRule.State).Offsets[1]) {
                        kept = true;
                        return name;
                    }
                } else if (type is ArrayType a) {
                    var stride = Stride(a);
                    name += $"[{offset / stride}]";
                    offset %= stride;
                    type = a.Element;
                } else if (type is PoolType pool) {
                    var layout = Measure.Pool(pool, LayoutRule.State);
                    if (offset < layout.Generations) return $"{name} (occupancy word {offset / sizeof(ulong)})";
                    if (offset < Measure.Number(pool, LayoutRule.State)) return $"{name}[{(offset - layout.Generations) / sizeof(uint)}] (generation)";
                    if (offset < layout.Slots) return $"{name} (its number)";
                    offset -= layout.Slots;
                    name += $"[{offset / layout.Stride}]";
                    offset %= layout.Stride;
                    type = pool.Element;
                } else if (type is EnumType { Optional: true } optional) {
                    var room = Measure.Named(optional, LayoutRule.State).Room;
                    if (offset < room) return name + " (tag)";
                    offset -= room;
                    type = optional.Values[1].Of!;
                } else if (type is HandleType) return name + (offset == 0 ? ".slot" : offset == sizeof(uint) ? ".generation" : ".population");
                else break;
            }
            if (scalar && type is VecType vector && offset / vector.Element.Size is var lane && lane < Lanes.Length)
                name += "." + Lanes[lane];
            if (type is ScalarType { Kind: { IsWide: true } number }) wide = (number, offset);
            return name;
        }
        return "input";
    }

    // Keep only the last writer of each byte during play. A sparse set of restart points also keeps
    // those times, so that an equal assignment and a skipped assignment are distinguishable on replay.
    sealed partial class History {
        const long CheckpointBytes = 32L << 20;
        readonly record struct Point(ulong Tick, byte[] Bytes, ulong[] Times);
        readonly List<Point> points = [];
        readonly ulong interval;
        readonly Compiled made;
        readonly WorldProduct world;
        readonly Recording? recording;
        /// <summary>The input of one tick, for a history without a recording.</summary>
        readonly TickInput? given;
        TickInput? InputOf(ulong tick) => given?.Tick == tick ? given : recording?.Inputs[(int)tick - 1];
        ulong startTick;
        readonly CallRecords.Playback play;
        readonly Dictionary<CallRecords.Runs, (Pir.Interpreter By, Module Code)> linked = [];
        readonly Dictionary<Function, Origin> origins = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<string, Dictionary<string, Front.ScriptWait>> scriptWaits = new(StringComparer.Ordinal);

        // Closing T can turn one source leaf into a whole record. Closing behaviour then
        // appends captures. Keep both the original numbering and the end of the real results.
        void Track(Function version, Function? source, Seq<Shape> types) {
            if (source is null) origins[version] = default;
            else if (types.Count == 0) origins[version] = origins.GetValueOrDefault(source, new Origin(source));
            else {
                var widths = types.Select(t => t.Leaves.Count()).ToArray();
                int[] Map(IEnumerable<PType> leaves) => [.. leaves.SelectMany((t, k) => Enumerable.Repeat(k, t.IsOpen ? widths[t.At] : 1))];
                origins[version] = new(source.Name, version.Results.Count, Map(source.Params.Select(v => v.Type)), Map(source.Results));
            }
        }
        ulong now;
        Slice? slice;
        public byte[] Memory => play.Memory;
        public ulong[] Last { get; }

        public History(Compiled made, WorldProduct world, Identity identity, ulong until, Recording? recording, TickInput? given = null) {
            (this.made, this.world, this.given) = (made, world, given);
            given?.Check(world.Plan, world.Layout);
            this.recording = recording;
            if (recording != null) {
                if (recording.Of.Family != world.World) throw new IOException($"The recording is for {recording.Of.Family}. Select that world.");
                if ((ulong)recording.Inputs.Count < until)
                    throw new IOException($"The recording ends at tick {recording.Inputs.Count}. Choose an earlier tick.");
                foreach (var input in recording.Inputs.Take((int)until)) input.Check(world.Plan, world.Layout);
            }
            Last = new ulong[world.Plan.ArenaSize];
            var capacity = Math.Max(1, CheckpointBytes / Math.Max(1, Last.LongLength * (1 + sizeof(ulong))));
            interval = 1 + (until - 1) / (ulong)capacity;
            var bodies = new Dictionary<ModuleProduct, (Module Pir, Dictionary<string, Front.ScriptWait> Waits)>(ReferenceEqualityComparer.Instance);
            Module Body(ModuleProduct product) {
                if (!bodies.TryGetValue(product, out var body)) {
                    body = ExplainedOf(made, product);
                    bodies.Add(product, body);
                    scriptWaits[product.Name] = body.Waits;
                }
                return body.Pir;
            }
            play = CallRecords.Wire(made.Modules, world, identity.World, (block, m, roots, memory) => {
                var code = Bodies.Linked(Body(m), roots, n => made.Modules.TryGetValue(n, out var p) ? Body(p) : null, origin: Track);
                var interpreter = new Pir.Interpreter(code, memory) {
                    MemoryBase = CallRecords.Begins,
                    Reached = (i, address, size) => { if (i is Pir.Store) Written((int)address, size); },
                };
                CallRecords.Runs run = (name, args) => {
                    interpreter.Steps = CallRecords.MostSteps;
                    return interpreter.Call(name, args);
                };
                linked.Add(run, (interpreter, code));
                return run;
            }, decisions: recording is not null || given is not null);
        }

        /// <summary>Modules that a plan added to the save. They begin in its first tick.</summary>
        readonly HashSet<Block> added = [];

        /// <summary>Takes the state of a save. If the save is of the plan before, as after a first tick that failed, migrates it as the node does.</summary>
        public void Restore(Checkpoint saved, string root) {
            var arena = PlaySnapshot.Arena(saved, LocalPlayer.Save(root, saved.Snapshot));
            if (saved.Plan != world.Plan.Hash) {
                var before = Files.LoadPlan(Path.Combine(root, "objects"), world.World, saved.Plan.ToString());
                if (before.Plan.ArenaDigest != world.Plan.ArenaDigest) {
                    var program = world.Plan.MigrationFrom(before.Plan.ArenaDigest)!;
                    arena = Arena.Migrate(program, arena, world.Plan, world.Layout, saved.Tick + 1, added);
                }
                arena.CopyTo(Memory);
                now = startTick = saved.Tick;
                return;
            }
            Arena.CheckRestore(world.Plan, world.Layout, arena);
            if (StateHash.Compute(saved.Of.World, saved.Tick, world.Plan.SimPlan, arena) != saved.State)
                throw new IOException("The saved state does not match its checkpoint. Restore the save or use --seed.");
            arena.CopyTo(Memory);
            now = startTick = saved.Tick;
        }

        void Written(int address, int size) {
            var offset = address - CallRecords.Begins;
            if ((uint)offset < Last.Length) Last.AsSpan(offset, size).Fill(now);
        }

        public void PlayTo(ulong tick) {
            while (now < tick) {
                if ((now - startTick) % interval == 0) points.Add(new(now, Memory[..Last.Length], (ulong[])Last.Clone()));
                Advance();
            }
        }

        void Advance() {
            now++;
            if (world.Plan.PrevCopies.Count != 0) {
                var old = Memory[..Last.Length];
                foreach (var copy in world.Plan.PrevCopies) {
                    Array.Copy(old, copy.From, Memory, copy.To, copy.Length);
                    Written(CallRecords.Begins + (int)copy.To, (int)copy.Length);
                }
            }
            var input = InputOf(now);
            if (input != null || world.Plan.Seats.Count > 0 || world.Plan.Asks.Count > 0) Input(input ?? TickInput.Empty(now));
            try {
                play.Advance(now, slice is null ? null : Enter, input?.Questions.Count > 0 ? Decide : null, now == startTick + 1 ? added : null, world.Plan.Answers.Any(a => a.Later) ? Answered : null);
            } catch (Refusal r) when (r.Code == "fault") {
                throw new TickFailed(now, r.Text);
            }
        }

        void Enter(CallRecords.Step step, string name) {
            var (run, code) = linked[step.Run];
            slice!.Enter(run, code, name);
            run.Observe = slice.Observe;
        }

        Slice Trace(ulong tick, Population? removed = null) {
            var start = points.Last(p => p.Tick < tick);
            Restart(start);
            while (now + 1 < tick) Advance();
            slice = new Slice(made, world, Last, tick, startTick, removed, origins, scriptWaits);
            Advance();
            foreach (var (run, _) in linked.Values) run.Observe = null;
            var result = slice;
            slice = null;
            return result;
        }

        // Search the dependencies of this particular write for a line absent from the
        // other source. A line can move. An unrelated edit elsewhere is not evidence.
        // Visit each tick once, newest first, so all its wanted locations are known.
        void Edited(Compiled other, Slice first, ulong tick, int offset, int limit, Action<string> say) {
            var alternatives = new Dictionary<Source, HashSet<string>>();
            foreach (var (name, module) in made.Modules) {
                var then = other.Modules.GetValueOrDefault(name)?.Source;
                if (module.Source is { } source && source != then)
                    alternatives[source] = (then?.Text ?? "").Split('\n').Select(line => line.Trim()).ToHashSet(StringComparer.Ordinal);
            }
            if (alternatives.Count == 0) return;
            var wanted = new SortedDictionary<ulong, HashSet<int>> { [tick] = [offset] };
            while (limit-- > 0 && wanted.Count != 0) {
                var (when, places) = wanted.Last();
                wanted.Remove(when);
                var trace = when == tick ? first : Trace(when);
                var seen = new HashSet<Cause>();
                var stack = new Stack<Cause>();
                if (trace.Removal is { } removal) stack.Push(removal);
                else foreach (var at in places)
                    if (trace.Writes.TryGetValue(CallRecords.Begins + at, out var value)) stack.Push(value);
                while (stack.TryPop(out var item)) {
                    if (!seen.Add(item)) continue;
                    if (item.Where is { } site && alternatives.TryGetValue(site.Source, out var lines) && !lines.Contains(site.Code)) {
                        say($"  Different source on this path at tick {when} in {site.Function}");
                        say($"    {site}");
                        return;
                    }
                    if (item.Earlier is { } earlier) {
                        if (!wanted.TryGetValue(earlier.Tick, out var prior)) wanted.Add(earlier.Tick, prior = []);
                        prior.Add(earlier.Offset);
                    }
                    foreach (var parent in item.Parents) stack.Push(parent);
                }
            }
        }

        public void Explain(ulong time, int offset, bool deeper, Action<string> say, Compiled? compared, Population? removed = null, bool waiting = false) {
            var pending = new Queue<(ulong Tick, int Offset)>();
            var visited = new HashSet<(ulong, int)>();
            var lines = deeper ? 80 : 18;
            var remaining = deeper ? 12 : 4;
            var told = new HashSet<(ulong Tick, long Number)>();
            pending.Enqueue((time, offset));
            while (lines > 0 && remaining > 0 && pending.TryDequeue(out var key)) {
                if (!visited.Add(key)) continue;
                var trace = Trace(key.Tick, key.Tick == time ? removed : null);
                if (compared != null && key.Tick == time)
                    Edited(compared, trace, time, offset, deeper ? 64 : 16, say);
                remaining--;
                var cause = waiting && key.Tick == time ? trace.WaitTests.GetValueOrDefault(key.Offset)
                    : trace.Removal ?? trace.Writes.GetValueOrDefault(key.Offset + CallRecords.Begins);
                if (cause is null)
                    throw new IOException($"Could not recover the write at tick {key.Tick}.");
                var seen = new HashSet<Cause>();
                var groups = new HashSet<Series>();
                // A loop can do substantial work before reaching the member that got an
                // answer. Keep the peer and both ticks visible, even on a short screen.
                if (recording != null) {
                    var search = new Stack<Cause>();
                    var visitedHere = new HashSet<Cause>();
                    var peers = new HashSet<string>();
                    search.Push(cause);
                    while (search.TryPop(out var link)) {
                        if (!visitedHere.Add(link)) continue;
                        if (link.FromPeer && link.Text is { } text && lines > 1) {
                            if (peers.Add(text)) { say($"  {text}"); lines--; }
                            seen.Add(link);
                        }
                        foreach (var parent in link.Parents) search.Push(parent);
                    }
                }
                var shown = new HashSet<(Site Site, bool? Held)>();
                // Several loads can read one value from before the tick.
                var values = new HashSet<string>();
                var here = new List<long>();
                var stack = new Stack<(Cause Cause, int Depth)>();
                stack.Push((cause, 1));
                while (lines > 0 && stack.TryPop(out var item)) {
                    var (node, depth) = item;
                    if (!seen.Add(node)) continue;
                    // Only a final value can depend on the whole loop. An intermediate
                    // read sees a prefix ending at the write from which it took its value.
                    if (node.Bare is var bare && bare != node && bare.Group is { } earlier && groups.Contains(earlier)) continue;
                    if (node.Group is { } series && !groups.Add(series)) continue;
                    // An earlier answer can hold this very step of the same tick with its causes.
                    if (node.Where is { } again && told.Contains((key.Tick, node.Number))) {
                        if (shown.Add((again, node.Held))) {
                            say($"{new string(' ', Math.Min(12, depth * 2))}{node.Text} (shown above)");
                            lines--;
                        }
                        continue;
                    }
                    if (node.Ordinal > 1) {
                        var counts = node == cause && node.Group?.Conditions is { } c ? $", condition true {c.Yes} times and false {c.No} times" : "";
                        say($"{new string(' ', Math.Min(12, depth * 2))}{node.Ordinal} writes{counts}. Showing the last write.");
                        lines--;
                    }
                    if (node.Text is not null && (node.Where is { } site ? shown.Add((site, node.Held)) : values.Add(node.Text))) {
                        say(new string(' ', Math.Min(12, depth * 2)) + node.Text);
                        if (node.Number != 0) here.Add(node.Number);
                        lines--;
                        depth++;
                    }
                    if (node.Earlier is { } previous) pending.Enqueue(previous);
                    foreach (var parent in node.Parents.Reverse()) stack.Push((parent, depth));
                    if (node.Ordinal > 1 && node.Group?.Before is { } start) stack.Push((start, depth));
                }
                told.UnionWith(here.Select(n => (key.Tick, n)));
            }
            if (!deeper && (lines == 0 || remaining == 0 && pending.Count != 0)) say("  Use --deeper for more.");
        }
    }
}
