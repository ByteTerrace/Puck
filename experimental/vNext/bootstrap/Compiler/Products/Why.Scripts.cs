using System.Buffers.Binary;
using Puck.Formats;

namespace Puck.Compiler;

internal static partial class Why {
    // The tag can share a word with kept locals. Only its first byte selects a wait.
    sealed record ScriptPlace(Front.ScriptWait Script, Source Source, int Tag, string Member = "") {
        public static Front.ScriptWait? Named(Compiled made, WorldProduct world, Block block, string name, StructType type, Dictionary<string, Dictionary<string, Front.ScriptWait>> waits) =>
            type.Fields is [{ Key: Scripts.Due }, { Key: Scripts.At }, ..] &&
            world.Made.GetValueOrDefault(block.Key) is { } product &&
            waits.TryGetValue(product.Name, out var byName) &&
            byName.TryGetValue(name, out var script) ? script : null;

        /// <summary>The struct in <paramref name="type"/> whose own script <paramref name="name"/> is, or null.</summary>
        public static StructType? Holder(LType type, string name) => type switch {
            StructType s => s.Fields.Any(f => f.Name == name && f.Type is StructType { Fields: [{ Key: Scripts.Due }, { Key: Scripts.At }, ..] }) ? s : s.Fields.Select(f => Holder(f.Type, name)).FirstOrDefault(h => h is not null),
            ArrayType a => Holder(a.Element, name), PoolType p => Holder(p.Element, name), _ => null,
        };

        public ulong Due(byte[] memory, int at) => BinaryPrimitives.ReadUInt64LittleEndian(memory.AsSpan(at));
        public string Value(byte[] memory, int at, ulong tick) {
            var tag = memory[at + Tag];
            var due = Due(memory, at);
            return Member switch {
                ".running" => tag == 0 ? "false" : "true",
                ".ticks_left" => (due > tick ? Math.Min(due - tick, uint.MaxValue) : 0).ToString(),
                _ => tag switch { 0 => "idle", 1 => "started", _ => "waiting" },
            };
        }
        public int? Wait(byte[] memory, int at) {
            // The first two say that the script does not run, and that it has not begun.
            const int First = 2;
            var nth = memory[at + Tag] - First;
            return (uint)nth < Script.Waits.Length ? Script.Waits[nth] : null;
        }

        public static bool IsUntil(Source source, int waitAt) =>
            source.Text.AsSpan(waitAt).StartsWith("until", StringComparison.Ordinal);

        public static ScriptPlace Of(Front.ScriptWait script, Source source, StructType type) =>
            new(script, source, Measure.Struct(type, LayoutRule.State).Offsets[1]);

        // A for that can wait is implemented by a loop with explicit tests for
        // its first turn and its saved end. Neither is an authored condition.
        public HashSet<int> Counters { get; } = [.. CountersIn(sourceOf: Source, nodeAt: Script.NodeAt)];
        static IEnumerable<int> CountersIn(Source sourceOf, int nodeAt) {
            using var tree = Front.Parse(sourceOf, new Diagnostics());
            var script = tree.Root.All(SyntaxKind.Script).FirstOrDefault(s => s.Span.Start == nodeAt);
            if (script.Tree is null) return [];
            return [.. Walk(script)];
            static IEnumerable<int> Walk(Syntax s) {
                if (s.Kind == SyntaxKind.For && s.Holds(SyntaxKind.Wait)) yield return s.Span.Start;
                foreach (var child in s.Nodes)
                    foreach (var counter in Walk(child)) yield return counter;
            }
        }

        public static Site SiteOf(Source source, int waitAt, string name) =>
            new(source, source.Position(waitAt).Line, name, typeof(Front.ScriptWait));
    }

    sealed partial record Location {
        public ScriptPlace? Script { get; init; }
    }

    sealed partial class Slice {
        public readonly Dictionary<int, Cause> WaitTests = [];
        readonly Dictionary<(string Module, string Name), (ScriptPlace Place, int Offset)> scripts = [];

        void Start(Front.ScriptWait script, Source source, StructType ownerType, StructType scriptType, int owner) {
            var key = (module, script.Name);
            if (!scripts.TryGetValue(key, out var field)) {
                int member = ownerType.Fields.ToList().FindIndex(f => f.Name == script.Name);
                field = (ScriptPlace.Of(script, source, scriptType), Measure.Struct(ownerType, LayoutRule.State).Offsets[member]);
                scripts.Add(key, field);
            }
            var at = owner + field.Offset;
            frame.ScriptAt = at;
            frame.Script = field.Place;
            var resume = field.Place.Wait(run.Memory, at);
            frame.Seeking = resume;
            frame.Invoked = null;
            var prior = last[at];
            // Replace compiler-generated dispatch tests with the actual start or deadline.
            if (Writes.TryGetValue(CallRecords.Begins + at, out var start)) {
                guard = start;
            } else if (resume is { } wait) {
                var site = ScriptPlace.SiteOf(source, wait, script.Name);
                var since = prior > 0 ? $"since tick {prior}" : $"already waiting at the save at tick {startTick}";
                var due = ScriptPlace.IsUntil(source, wait) ? $"checked at tick {tick}" : $"due at tick {field.Place.Due(run.Memory, at)}";
                guard = new Cause($"{site}  {since}, {due}", []) {
                    Where = site, Earlier = prior > 0 ? (prior, at) : null,
                };
            }
        }
    }
}
