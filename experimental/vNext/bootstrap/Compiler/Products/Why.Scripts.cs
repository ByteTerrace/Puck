using System.Buffers.Binary;
using Puck.Formats;

namespace Puck.Compiler;

internal static partial class Why {
    // The tag can share a word with kept locals. Only its first byte selects a wait.
    sealed record ScriptPlace(ScriptSymbol Script, int Tag, string Member = "") {
        public static ScriptSymbol? Named(WorldProduct world, Block block, string name, StructType type) =>
            type.Fields is [{ Key: Scripts.Due }, { Key: Scripts.At }, ..] &&
            world.Made.GetValueOrDefault(block.Key)?.Symbol?.Functions.FirstOrDefault(f => f.Name == name)?.Script is { } script &&
            script.Type!.ToLayout() == type ? script : null;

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
        public Syntax? Wait(byte[] memory, int at) {
            var nth = memory[at + Tag] - ScriptSymbol.First;
            return (uint)nth < Script.Stands.Count ? Script.Stands[nth].Wait : null;
        }

        public static ScriptPlace Of(ScriptSymbol script) =>
            new(script, Measure.Struct((StructType)script.Type!.ToLayout(), LayoutRule.State).Offsets[1]);

        // A for that can wait is implemented by a loop with explicit tests for
        // its first turn and its saved end. Neither is an authored condition.
        public HashSet<int> Counters { get; } = [.. CountersIn(Script.Syntax)];
        static IEnumerable<int> CountersIn(Syntax s) {
            if (s.Kind == SyntaxKind.For && s.Holds(SyntaxKind.Wait)) yield return s.Span.Start;
            foreach (var child in s.Nodes)
                foreach (var counter in CountersIn(child)) yield return counter;
        }

        public static Site SiteOf(Syntax wait, string name) {
            var source = wait.Tree.Source;
            return new(source, source.Position(wait.Span.Start).Line, name, typeof(ScriptSymbol));
        }
    }

    sealed partial record Location {
        public ScriptPlace? Script { get; init; }
    }

    sealed partial class Slice {
        public readonly Dictionary<int, Cause> WaitTests = [];
        readonly Dictionary<ScriptSymbol, (ScriptPlace Place, int Offset)> scripts = [];

        void Start(ScriptSymbol script, int owner) {
            if (!scripts.TryGetValue(script, out var field)) {
                var record = script.Of is null ? made.Modules[module].State.Root
                    : (StructType)((Ty.Ref)script.Step.Parameters[0].Type).Target.ToLayout();
                int member = record.Fields.ToList().FindIndex(f => f.Name == script.Name);
                field = (ScriptPlace.Of(script), Measure.Struct(record, LayoutRule.State).Offsets[member]);
                scripts.Add(script, field);
            }
            var at = owner + field.Offset;
            frame.ScriptAt = at;
            frame.Script = field.Place;
            var resume = field.Place.Wait(run.Memory, at);
            frame.Seeking = resume?.Span.Start;
            frame.Invoked = null;
            var prior = last[at];
            // Replace compiler-generated dispatch tests with the actual start or deadline.
            if (Writes.TryGetValue(CallRecords.Begins + at, out var start)) {
                guard = start;
            } else if (resume is { } wait) {
                var site = ScriptPlace.SiteOf(wait, script.Name);
                var since = prior > 0 ? $"since tick {prior}" : $"already waiting at the save at tick {startTick}";
                var due = wait.Has("until") ? $"checked at tick {tick}" : $"due at tick {field.Place.Due(run.Memory, at)}";
                guard = new Cause($"{site}  {since}, {due}", []) {
                    Where = site, Earlier = prior > 0 ? (prior, at) : null,
                };
            }
        }
    }
}
