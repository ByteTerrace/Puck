using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Answers questions about the state after a tick by replaying the checked source.</summary>
internal static partial class Why {
    internal static void Say(string path, string field, ulong tick, string dice, bool deeper, Action<string> say) {
        var files = Files.Find([path]);
        var root = Files.Root(files);
        var made = new Session().Compile([.. files.Select(file => Files.Read(root, file))], true);
        if (!made.Succeeded) throw new IOException(string.Join('\n', made.Diagnostics));
        if (made.Worlds.Count != 1) throw new IOException("Give the sources of one world.");
        var world = made.Worlds.Single();
        var place = Find(world, field);
        var history = new History(made, world, LocalPlayer.IdentityOf(world.World, dice), tick);
        history.PlayTo(tick);
        var time = history.Last[place.Offset];
        var answer = place.Read(history.Memory);
        say($"{field} = {answer} after tick {tick} ({(time == 0 ? "never written" : $"last written at tick {time}")})");
        if (time != 0) history.Explain(time, place.Offset, deeper, say);
    }

    sealed record Location(int Offset, Kind Kind) {
        public string Read(byte[] arena) => LocalPlayer.Number(Kind, arena.AsSpan(Offset));
    }

    static Location Find(WorldProduct world, string field) {
        var path = field.Split('.');
        if (path.Length != 2) throw new IOException("Give a field as `instance.field`.");
        var block = world.Plan.Blocks.FirstOrDefault(b => b.Key == path[0])
            ?? throw new IOException($"World `{world.World}` has no instance `{path[0]}`.");
        var layout = world.Layout(block.Layout);
        var member = layout.Root.Fields.FirstOrDefault(f => f.Name == path[1]);
        if (member is null) {
            var other = world.Plan.Blocks.FirstOrDefault(b => world.Layout(b.Layout).Root.Fields.Any(f => f.Name == path[1]));
            throw new IOException($"`{block.Key}` has no field `{path[1]}`." + (other is null ? "" : $" Try `{other.Key}.{path[1]}`."));
        }
        if (member.Type is not ScalarType s) throw new IOException($"Choose a scalar field of `{field}`.");
        return new((int)block.Offset + layout.Locate(member.Key).Offset, s.Kind);
    }

    // Keep only the last writer of each byte during play. A sparse set of restart points also keeps
    // those times, so that an equal assignment and a skipped assignment are distinguishable on replay.
    sealed class History {
        const long CheckpointBytes = 32L << 20;
        readonly record struct Point(ulong Tick, byte[] Bytes, ulong[] Times);
        readonly List<Point> points = [];
        readonly ulong interval;
        readonly Compiled made;
        readonly WorldProduct world;
        readonly CallRecords.Playback play;
        readonly Dictionary<Interpreter, Module> linked = [];
        ulong now;
        Slice? slice;
        public byte[] Memory => play.Memory;
        public ulong[] Last { get; }

        public History(Compiled made, WorldProduct world, Identity identity, ulong until) {
            (this.made, this.world) = (made, world);
            Last = new ulong[world.Plan.ArenaSize];
            var capacity = Math.Max(1, CheckpointBytes / Math.Max(1, Last.LongLength * (1 + sizeof(ulong))));
            interval = 1 + (until - 1) / (ulong)capacity;
            var bodies = new Dictionary<ModuleProduct, Module>(ReferenceEqualityComparer.Instance);
            Module Body(ModuleProduct product) {
                if (!bodies.TryGetValue(product, out var body))
                    bodies.Add(product, body = Lowering.Explained(product.Symbol!, product.Given));
                return body;
            }
            play = CallRecords.Wire(made.Modules, world, identity.World, (block, m, roots, memory) => {
                var code = Bodies.Linked(Body(m), roots, n => made.Modules.TryGetValue(n, out var p) ? Body(p) : null);
                var interpreter = new Interpreter(code, memory) { MemoryBase = CallRecords.Begins, Writing = Written };
                linked.Add(interpreter, code);
                return interpreter;
            });
        }

        void Written(int address, int size) {
            var offset = address - CallRecords.Begins;
            if ((uint)offset < Last.Length) Last.AsSpan(offset, size).Fill(now);
        }

        public void PlayTo(ulong tick) {
            while (now < tick) {
                if (now % interval == 0) points.Add(new(now, Memory[..Last.Length], (ulong[])Last.Clone()));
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
            play.Advance(now, slice is null ? null : Enter);
        }

        void Enter(CallRecords.Step step, string name) {
            slice!.Enter(step.Run, linked[step.Run], name);
            step.Run.Observe = slice.Observe;
        }

        Slice Trace(ulong tick) {
            var start = points.Last(p => p.Tick < tick);
            start.Bytes.CopyTo(Memory, 0);
            start.Times.CopyTo(Last, 0);
            now = start.Tick;
            while (now + 1 < tick) Advance();
            slice = new Slice(made, world, Last, tick);
            Advance();
            foreach (var run in linked.Keys) run.Observe = null;
            var result = slice;
            slice = null;
            return result;
        }

        public void Explain(ulong time, int offset, bool deeper, Action<string> say) {
            var pending = new Queue<(ulong Tick, int Offset)>();
            var visited = new HashSet<(ulong, int)>();
            var lines = deeper ? 80 : 18;
            var remaining = deeper ? 12 : 4;
            pending.Enqueue((time, offset));
            while (lines > 0 && remaining > 0 && pending.TryDequeue(out var key)) {
                if (!visited.Add(key)) continue;
                var trace = Trace(key.Tick);
                remaining--;
                if (!trace.Writes.TryGetValue(key.Offset + CallRecords.Begins, out var cause))
                    throw new IOException($"Could not recover the write at tick {key.Tick}.");
                var seen = new HashSet<Cause>();
                var stack = new Stack<(Cause Cause, int Depth)>();
                stack.Push((cause, 1));
                while (lines > 0 && stack.TryPop(out var item)) {
                    var (node, depth) = item;
                    if (!seen.Add(node)) continue;
                    if (node.Text is not null) {
                        say(new string(' ', Math.Min(12, depth * 2)) + node.Text);
                        lines--;
                        depth++;
                    }
                    if (node.Earlier is { } previous) pending.Enqueue(previous);
                    foreach (var parent in node.Parents.Reverse()) stack.Push((parent, depth));
                }
            }
            if (!deeper && (lines == 0 || remaining == 0 && pending.Count != 0)) say("  Use --deeper for more.");
        }
    }
}
