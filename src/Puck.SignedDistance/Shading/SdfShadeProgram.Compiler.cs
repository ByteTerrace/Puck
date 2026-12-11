using Puck.Maths;
using System.Globalization;

using Puck.Abstractions.Compilation;

namespace Puck.SignedDistance;

public sealed partial class SdfShadeProgram {
    private sealed record Node(SdfShadeOp Op, SdfShadeType Type, Node[] Args, uint[] Bits, uint Immediate, UInt128 Key, SdfPaintShape? Shape = null);
    private sealed partial class Compiler(SdfShadeDefinition source) {
        private readonly StructuralInterner<Node> m_nodes = new();
        private readonly Dictionary<UInt128, SdfShadeShape> m_shapeDefinitions = [];
        // The name each field or lane read's key was taken from (SdfShadeOps.NameKey), which the canonical document writes
        // back.
        private readonly Dictionary<uint, string> m_fieldNames = [];
        private readonly Dictionary<SdfShadeExpression, Node>[] m_expressionCache = Enumerable.Range(count: PhaseCount, start: 0)
            .Select(selector: _ => new Dictionary<SdfShadeExpression, Node>(comparer: ReferenceEqualityComparer.Instance)).ToArray();
        private readonly Dictionary<(SdfShadePhase Phase, string Name), Node> m_values = [];
        private readonly List<SdfShadeValue> m_canonicalValues = [];
        private readonly List<SdfShadeParameter> m_parameters = [];
        private readonly Dictionary<int, int> m_slots = [];
        private readonly List<uint> m_constants = [];
        private readonly List<(SdfPaintShape Shape, int Relative)> m_shapes = [];
        private readonly List<(SdfShadeInstruction Op, int Word)> m_relocations = [];

        private SdfShadeReads m_reads;
        private int m_visits;

        public SdfShadeProgram Compile() {
            if ((source is null) || (source.Name is null) || (source.Parameters is null) || (source.Outputs is null)) { Fail(code: "PUCK127", message: "A shade definition requires a name, parameters and outputs."); }
            if (source.Outputs.Count > 32) { Fail(code: "PUCK129", message: "Shade program exceeds its static capacity."); }
            if (source.Parameters.Any(predicate: p => ((p is null) || string.IsNullOrEmpty(value: p.Name) || (p.Bits is null)))) { Fail(code: "PUCK127", message: "A shade parameter requires a name, type and bits."); }
            if (source.Parameters.Select(selector: p => p.Name).Distinct(comparer: StringComparer.Ordinal).Count() != source.Parameters.Count) {
                Fail(code: "PUCK127", message: "Duplicate shade parameter.");
            }
            foreach (var parameter in source.Parameters) { ValidateBits(parameter.Type, parameter.Bits); }
            foreach (var value in (source.Values ?? [])) {
                if ((value is null) || string.IsNullOrEmpty(value: value.Name)) { Fail(code: "PUCK127", message: "A shade value requires a name and expression."); }
                if (((uint)value.Phase) >= PhaseCount) { Fail(code: "PUCK126", message: "Unknown shade phase."); }
                var lowered = Lower(value.Value, value.Phase, 0);

                if (!m_values.TryAdd(key: (value.Phase, value.Name), value: lowered)) { Fail(code: "PUCK128", message: "Shade value is defined twice."); }
            }
            var outputs = new List<(SdfShadePhase Phase, string Name, Node Value)>();

            foreach (var output in source.Outputs) {
                if ((output is null) || (output.Name is null)) { Fail(code: "PUCK127", message: "A shade output requires a name and expression."); }
                var type = OutputType(output.Phase, output.Name);
                var node = Lower(output.Value, output.Phase, 0);

                if (node.Type != type) { Fail(code: "PUCK127", message: $"Output '{output.Name}' needs {type}, got {node.Type}."); }
                if (outputs.Any(predicate: o => ((o.Phase == output.Phase) && (o.Name == output.Name)))) { Fail(code: "PUCK127", message: "Duplicate shade output."); }
                outputs.Add(item: (output.Phase, output.Name, node));
            }
            outputs.Sort(comparison: (a, b) => ((a.Phase != b.Phase) ? a.Phase.CompareTo(target: b.Phase) : StringComparer.Ordinal.Compare(x: a.Name, y: b.Name)));
            Fuse(outputs: outputs);
            CanonicalizeParameters(outputs: outputs);
            var phases = new SdfShadeInstruction[PhaseCount][];
            var bindings = new List<SdfShadeBinding>();
            var costs = new uint[PhaseCount];

            for (var phase = 0; (phase < PhaseCount); phase++) {
                var instructions = new List<SdfShadeInstruction>();
                var registers = new Dictionary<UInt128, SdfShadeOperand>();

                foreach (var output in outputs.Where(predicate: o => (((int)o.Phase) == phase))) {
                    bindings.Add(item: new(output.Phase, output.Name, Emit(node: output.Value)));
                }
                phases[phase] = instructions.ToArray();

                SdfShadeOperand Emit(Node node) {
                    if (registers.TryGetValue(key: node.Key, value: out var found)) { return found; }
                    var args = node.Args.Select(selector: Emit).ToArray();

                    if (instructions.Count >= MaxOps) { Fail(code: "PUCK129", message: $"Shade instruction count exceeds {MaxOps}."); }
                    var result = new SdfShadeOperand(index: instructions.Count, type: node.Type);
                    var immediate = node.Immediate;

                    if (node.Op == SdfShadeOp.Parameter) {
                        if (!m_slots.TryGetValue(key: ((int)immediate), value: out var slot)) {
                            if (m_parameters.Count >= MaxParameters) { Fail(code: "PUCK129", message: $"Shade program exceeds {MaxParameters} live runtime slots."); }
                            slot = m_parameters.Count; m_slots.Add(key: ((int)immediate), value: slot); m_parameters.Add(item: source.Parameters[((int)immediate)]);
                        }
                        immediate = ((uint)slot);
                    }
                    if (node.Op == SdfShadeOp.Constant) {
                        immediate = ((uint)(m_constants.Count / 4));
                        m_constants.AddRange(collection: node.Bits);
                        while ((m_constants.Count % 4) != 0) { m_constants.Add(item: 0); }
                    }
                    if (node.Shape is { } shape) {
                        immediate = ((uint)(m_constants.Count / 4));
                        m_shapes.Add(item: (shape, ((int)immediate)));
                        m_constants.AddRange(collection: [((uint)shape.Type), ((uint)shape.Table.Count), (shape.Bound.IsUnbounded ? 1u : 0u), 0u]);
                        AddVector(vector: shape.Data0At(tableVector: (((int)immediate) + 7)));
                        AddVector(vector: shape.Data1);
                        AddVector(vector: new(value: shape.Scale, w: SdfDerivedLanes.ScaleCorrection(scale: shape.Scale)));
                        AddVector(vector: new(value: shape.Bound.Center, w: 0f));
                        AddVector(vector: new(value: shape.Bound.HalfExtents, w: 0f));
                        AddVector(vector: new(shape.Rotation.X, shape.Rotation.Y, shape.Rotation.Z, shape.Rotation.W));
                        m_reads |= SdfShadeReads.Footprint;
                        m_constants.AddRange(collection: shape.Table.Select(selector: BitConverter.SingleToUInt32Bits));
                        while ((m_constants.Count % 4) != 0) { m_constants.Add(item: 0); }
                    }
                    if (node.Op == SdfShadeOp.Input) { m_reads |= SdfShadeOps.Inputs[((int)immediate)].Reads; }
                    // A lane read by name reads whichever world lane carries the name.
                    if (node.Op == SdfShadeOp.Lane) { m_reads |= SdfShadeReads.WorldLanes; }
                    var op = new SdfShadeInstruction(node.Op, result, args, immediate);

                    instructions.Add(item: op); registers.Add(key: node.Key, value: result);
                    m_canonicalValues.Add(item: new(((SdfShadePhase)phase), $"r{result.Index}", Canonical(args: args, node: node)));
                    costs[phase] = checked(((costs[phase] + SdfShadeOps.Get(op: node.Op).Work) + ((node.Shape is { } costShape) ? SdfShadeCost.Shape(shape: costShape) : 0u)));
                    if (checked((((costs[0] + costs[1]) + costs[2]) + costs[3])) > MaxPhaseWork) { Fail(code: "PUCK129", message: $"Shade work exceeds {MaxPhaseWork}."); }
                    return result;
                }
            }
            // The stage runs an ink phase only where one of its line inputs is live (the gate in sdfShadeInkPhase), so one
            // that reads none could never run.
            if ((phases[((int)SdfShadePhase.Ink)].Length != 0) && !phases[((int)SdfShadePhase.Ink)].Any(predicate: static op =>
                ((op.Op == SdfShadeOp.Input) && (SdfShadeOps.Inputs[((int)op.Immediate)].Name is var name) && ((name == "ink.line") || SdfShadeOps.EdgeInputs.Contains(value: name))))) {
                Fail(code: "PUCK126", message: "An ink phase runs only where a line is: it must read ink.line or an edge.* distance.");
            }
            var canonicalOutputs = bindings.Select(selector: o => new SdfShadeOutput(o.Phase, o.Name, new("value", Name: $"r{o.Value.Index}"))).ToArray();

            // The straight-line arm a specialized kernel emits computes each canonical value once (no rematerialization,
            // which only the interpreter's bounded registers need), without the interpreter's per-instruction decode and
            // register selection (SdfShadeOps.DispatchWork).
            var straight = phases.Select(selector: static phase => phase.ToArray()).ToArray();
            var straightBindings = bindings.ToArray();
            var straightCosts = new uint[PhaseCount];

            for (var phase = 0; (phase < phases.Length); phase++) {
                phases[phase] = Allocate(phases[phase], ((SdfShadePhase)phase), bindings);
                costs[phase] = 0;
                foreach (var instruction in phases[phase]) { costs[phase] = checked((costs[phase] + WorkOf(instruction: instruction))); }
                foreach (var instruction in straight[phase]) { straightCosts[phase] = checked((straightCosts[phase] + (WorkOf(instruction: instruction) - SdfShadeOps.DispatchWork))); }
            }
            uint WorkOf(SdfShadeInstruction instruction) => checked((SdfShadeOps.Get(op: instruction.Op).Work + ((instruction.Op == SdfShadeOp.Shape)
                ? SdfShadeCost.Shape(shape: m_shapes.First(predicate: s => (s.Relative == instruction.Immediate)).Shape) : 0u)));
            if (costs.Aggregate(func: static (sum, cost) => checked((sum + cost)), seed: 0UL) > MaxPhaseWork) { Fail(code: "PUCK129", message: $"Shade work exceeds {MaxPhaseWork} after register allocation."); }
            if (checked(((64UL * GlassInterfaces) * PixelWork(costs: costs, lights: MaxLightWalk))) > MaxWork) { Fail(code: "PUCK129", message: "Shade work exceeds the dispatch bound for a complete glass group at the maximum light walk."); }
            // Header: instruction ranges for each phase, constant and layout ranges, then the identity the constructor
            // writes. Every range is vector relative.
            const int InstructionVectors = 3;
            var words = new List<uint>(collection: Enumerable.Repeat(count: (HeaderVectors * 4), element: 0u));

            for (var phase = 0; (phase < PhaseCount); phase++) {
                words[(phase * 4)] = ((uint)(words.Count / 4)); words[((phase * 4) + 1)] = ((uint)phases[phase].Length);
                words[((phase * 4) + 2)] = costs[phase];
                foreach (var op in phases[phase]) {
                    var start = words.Count;

                    words.AddRange(collection: [((uint)op.Op), ((uint)op.Result.Index), ((uint)op.Result.Type) | (op.OutputMask << 8), op.Immediate]);
                    for (var arg = 0; (arg < 4); arg++) { words.Add(item: ((arg < op.Operands.Count) ? (uint)op.Operands[arg].Index : 0u)); }
                    for (var arg = 0; (arg < 4); arg++) { words.Add(item: ((arg < op.Operands.Count) ? (uint)op.Operands[arg].Type : 0u)); }
                    if (op.Op is SdfShadeOp.Constant or SdfShadeOp.Shape) { m_relocations.Add(item: (op, (start + 3))); }
                }
            }
            var constantsOffset = ((uint)(words.Count / 4));
            // The surface phase's fourth header word holds the reads; every other phase's holds its assigned outputs
            // (AssignedOutputs), which the stage reads before the phase runs to leave out the default terms the phase
            // replaces.
            const int Layout = (LayoutVector * 4);

            words[3] = ((uint)m_reads);
            for (var phase = 1; (phase < PhaseCount); phase++) { words[((phase * 4) + 3)] = AssignedOutputs(outputs: bindings, phase: ((SdfShadePhase)phase)); }

            words[Layout] = constantsOffset; words[(Layout + 1)] = ((uint)(m_constants.Count / 4));
            words.AddRange(collection: m_constants);
            foreach (var (shape, relative) in m_shapes) {
                var data0 = shape.Data0At(tableVector: checked(((((int)constantsOffset) + relative) + 7)));
                var start = checked((((((int)constantsOffset) + relative) + 1) * 4));

                words[start] = BitConverter.SingleToUInt32Bits(value: data0.X);
                RequireRange(((uint)(words.Count / 4)), checked(((constantsOffset + ((uint)relative)) + 7)), ((uint)shape.Table.Count.CeilingDivide(divisor: 4)));
            }
            foreach (var (_, word) in m_relocations) { words[word] = checked((words[word] + constantsOffset)); }
            words[(Layout + 2)] = ((uint)(words.Count / 4)); words[(Layout + 3)] = ((uint)m_parameters.Count);
            var parameterWords = new List<uint>();

            foreach (var parameter in m_parameters) {
                words.AddRange(collection: [((uint)parameter.Type), 0u, 0u, 0u]);
                parameterWords.AddRange(collection: parameter.Bits);
                while ((parameterWords.Count % 4) != 0) { parameterWords.Add(item: 0u); }
            }
            // Output bindings are part of identity as well as the executable instructions.
            foreach (var binding in bindings) {
                words.AddRange(collection: [((uint)binding.Phase), OutputIndex(binding.Phase, binding.Name), ((uint)binding.Value.Index), ((uint)binding.Value.Type)]);
            }
            var sliceLength = ((uint)(words.Count / 4));

            for (var phase = 0; (phase < PhaseCount); phase++) {
                RequireRange(sliceLength, words[(phase * 4)], checked((words[((phase * 4) + 1)] * InstructionVectors)));
            }
            RequireRange(sliceLength, constantsOffset, ((uint)(m_constants.Count / 4)));
            RequireRange(sliceLength, words[(Layout + 2)], words[(Layout + 3)]);
            for (var phase = 0; (phase < PhaseCount); phase++) {
                for (var i = 0; (i < phases[phase].Length); i++) {
                    var op = phases[phase][i];

                    phases[phase][i] = new(op.Op, op.Result, op.Operands.ToArray(), words[(((((int)words[(phase * 4)]) * 4) + (i * 12)) + 3)], op.OutputMask);
                }
                // The canonical values address their constants and shape descriptors as the allocated stream does.
                for (var i = 0; (i < straight[phase].Length); i++) {
                    var op = straight[phase][i];

                    if (op.Op is SdfShadeOp.Constant or SdfShadeOp.Shape) { straight[phase][i] = new(op.Op, op.Result, op.Operands.ToArray(), checked((op.Immediate + constantsOffset))); }
                }
            }
            var canonical = new SdfShadeDefinition(source.Name,
                Array.AsReadOnly(array: m_parameters.Select(selector: (p, i) => new SdfShadeParameter($"p{i}", p.Type, Array.AsReadOnly(array: p.Bits.ToArray()))).ToArray()),
                Array.AsReadOnly(array: canonicalOutputs),
                Array.AsReadOnly(array: m_canonicalValues.ToArray()));

            return new SdfShadeProgram(canonical, words.ToArray(), parameterWords.ToArray(), m_parameters.Select(selector: p => p.Type).ToArray(),
                phases, bindings.ToArray(), costs, new(costs: straightCosts, outputs: straightBindings, phases: straight), m_reads);

            SdfShadeExpression Canonical(Node node, SdfShadeOperand[] args) => new(SdfShadeOps.Get(op: node.Op).Name,
                ((args.Length == 0) ? null : Array.AsReadOnly(array: args.Select(selector: a => new SdfShadeExpression("value", Name: $"r{a.Index}")).ToArray())),
                node.Op switch {
                    SdfShadeOp.Parameter => $"p{m_slots[((int)node.Immediate)]}",
                    SdfShadeOp.Input => SdfShadeOps.Inputs[((int)node.Immediate)].Name,
                    SdfShadeOp.Component or SdfShadeOp.CellsGradient => node.Immediate.ToString(provider: CultureInfo.InvariantCulture),
                    SdfShadeOp.Field or SdfShadeOp.FieldGradient or SdfShadeOp.Lane => m_fieldNames[node.Immediate],
                    _ => null,
                }, ((node.Op == SdfShadeOp.Constant) ? node.Type : SdfShadeType.Float),
                ((node.Op == SdfShadeOp.Constant) ? Array.AsReadOnly(array: node.Bits.ToArray()) : null),
                m_shapeDefinitions.GetValueOrDefault(key: node.Key));
        }

        // Parameter declarations are bindings, not code order. Label live slots by their uses in the output graph,
        // treating commutative edges as unordered. Data breaks only structurally indistinguishable ties, so renaming,
        // reordering or deleting an unused declaration cannot change executable code or misassociate its values.
        // A slot's description differs from the description with every parameter anonymous only on the nodes that
        // reach that slot's parameter, so each slot recomputes its cone and reads the shared anonymous description
        // everywhere else: the same labels as describing the whole graph per slot, in work proportional to the cones.
        private void CanonicalizeParameters(List<(SdfShadePhase Phase, string Name, Node Value)> outputs) {
            var live = new HashSet<uint>();
            var visited = new HashSet<Node>(comparer: ReferenceEqualityComparer.Instance);
            var users = new Dictionary<Node, List<Node>>(comparer: ReferenceEqualityComparer.Instance);
            var slots = new Dictionary<uint, List<Node>>();

            foreach (var output in outputs) { Visit(node: output.Value); }
            void Visit(Node node) {
                if (!visited.Add(item: node)) { return; }
                if (node.Op == SdfShadeOp.Parameter) {
                    live.Add(item: node.Immediate);
                    if (!slots.TryGetValue(key: node.Immediate, value: out var uses)) { slots.Add(key: node.Immediate, value: uses = []); }
                    uses.Add(item: node);
                }
                foreach (var arg in node.Args) {
                    if (!users.TryGetValue(key: arg, value: out var parents)) { users.Add(key: arg, value: parents = []); }
                    parents.Add(item: node);
                    Visit(node: arg);
                }
            }
            var anonymous = new Dictionary<Node, UInt128>(comparer: ReferenceEqualityComparer.Instance);

            UInt128 Anonymous(Node node) {
                if (anonymous.TryGetValue(key: node, value: out var found)) { return found; }
                var args = node.Args.Select(selector: Anonymous).ToArray();

                if (SdfShadeOps.Get(op: node.Op).Commutative) { Array.Sort(array: args); }
                return anonymous[node] = Key(node.Op, node.Type, ((node.Op == SdfShadeOp.Parameter) ? 0u : node.Immediate), node.Bits, args);
            }
            var order = live.Select(selector: slot => {
                var cone = new HashSet<Node>(comparer: ReferenceEqualityComparer.Instance);
                var pending = new Stack<Node>(collection: slots[slot]);

                while (pending.TryPop(result: out var reached)) {
                    if (!cone.Add(item: reached) || !users.TryGetValue(key: reached, value: out var parents)) { continue; }
                    foreach (var parent in parents) { pending.Push(item: parent); }
                }
                var cache = new Dictionary<Node, UInt128>(comparer: ReferenceEqualityComparer.Instance);

                UInt128 Describe(Node node) {
                    if (!cone.Contains(item: node)) { return Anonymous(node: node); }
                    if (cache.TryGetValue(key: node, value: out var found)) { return found; }
                    var args = node.Args.Select(selector: Describe).ToArray();

                    if (SdfShadeOps.Get(op: node.Op).Commutative) { Array.Sort(array: args); }
                    var immediate = ((node.Op == SdfShadeOp.Parameter) ? ((node.Immediate == slot) ? 1u : 0u) : node.Immediate);

                    return cache[node] = Key(node.Op, node.Type, immediate, node.Bits, args);
                }
                return (Slot: slot, Context: string.Join(separator: ';', values: outputs.Select(selector: o => $"{((int)o.Phase)}:{o.Name}:{Describe(node: o.Value):X32}")),
                    Data: string.Join(separator: ',', values: source.Parameters[((int)slot)].Bits.Select(selector: b => b.ToString(format: "X8", provider: CultureInfo.InvariantCulture))));
            }).OrderBy(p => p.Context, StringComparer.Ordinal).ThenBy(p => p.Data, StringComparer.Ordinal)
                .Select(selector: (p, i) => (p.Slot, Index: ((uint)i))).ToDictionary(elementSelector: p => p.Index, keySelector: p => p.Slot);
            var rewritten = new Dictionary<Node, Node>(comparer: ReferenceEqualityComparer.Instance);
            // Rewritten keys name parameters by canonical slot, the lowered nodes' keys by declared slot, so the two
            // key spaces intern apart: one table would answer a rewritten parameter with the lowered node of another
            // parameter whose declared slot equals its canonical one.
            var canonical = new StructuralInterner<Node>();

            Node Rewrite(Node node) {
                if (rewritten.TryGetValue(key: node, value: out var found)) { return found; }
                var args = node.Args.Select(selector: Rewrite).ToArray();

                if (SdfShadeOps.Get(op: node.Op).Commutative && (args[0].Key > args[1].Key)) { (args[0], args[1]) = (args[1], args[0]); }
                var key = Key(node.Op, node.Type, ((node.Op == SdfShadeOp.Parameter) ? order[node.Immediate] : node.Immediate), node.Bits, KeysOf(args: args));

                if (m_shapeDefinitions.TryGetValue(key: node.Key, value: out var shape)) { m_shapeDefinitions[key] = shape; }
                return rewritten[node] = canonical.Intern(key, (Node: node, Args: args), static (interned, made) => made.Node with { Args = made.Args, Key = interned });
            }
            for (var i = 0; (i < outputs.Count); i++) { var output = outputs[i]; outputs[i] = (output.Phase, output.Name, Rewrite(node: output.Value)); }
        }
        // The node key: the structural key every SDF compiler graph interns by (StructuralKey).
        private static UInt128 Key(SdfShadeOp op, SdfShadeType type, uint immediate, uint[] bits, UInt128[] args) =>
            StructuralKey.Of(immediate: immediate, kind: ((uint)op), operands: args, type: ((uint)type), words: bits);
        private static UInt128[] KeysOf(Node[] args) {
            var keys = ((args.Length == 0) ? [] : new UInt128[args.Length]);

            for (var index = 0; (index < args.Length); index++) { keys[index] = args[index].Key; }
            return keys;
        }
        // Bounded named registers, with deterministic rematerialization instead of a GPU spill array. Canonical
        // values remain immutable: an evicted value is recomputed from its pure dependencies. The final stream,
        // including recomputation, is priced before admission.
        // Values are computed on demand: each output's instruction is emitted at its turn in source order, which is the
        // only place it writes its output (so two writes of one output keep their order), and pulls in what it reads, the
        // operand needing the most registers first. A value is wanted while a reader of it is yet to be emitted, or has
        // been and is itself still wanted: that reader evicted is computed again from the value. A value's register is
        // released once it is no longer wanted. When the registers are full, the value evicted is one not wanted, else the
        // one cheapest to recompute for the reads it still owes (its work and that of each operand no register holds,
        // times those reads, by power of two), else the one read again latest. Without the second kind of read a field many chains read (a lane's decoded
        // mood under every table's comparisons) is released after the first chain and recomputed for each later one.
        private static SdfShadeInstruction[] Allocate(SdfShadeInstruction[] instructions, SdfShadePhase phase, List<SdfShadeBinding> bindings) {
            var count = instructions.Length;
            var slots = Enumerable.Repeat(count: count, element: -1).ToArray();
            var owners = Enumerable.Repeat(count: MaxRegisters, element: -1).ToArray();
            var masks = new uint[count];
            var outputSlots = new int[count];
            var pressure = new int[count];
            var work = new int[count];
            var recompute = new Dictionary<int, long>();
            var readers = new List<int>[count];
            var remaining = new int[count];
            var nextReader = new int[count];
            var emitted = new bool[count];

            for (var i = 0; (i < count); i++) {
                readers[i] = [];
                pressure[i] = Math.Max(val1: 1, val2: instructions[i].Operands.Select(selector: a => pressure[a.Index]).OrderDescending().Select(selector: (need, held) => (need + held)).DefaultIfEmpty(defaultValue: 1).Max());
                work[i] = ((int)SdfShadeOps.Get(op: instructions[i].Op).Work);
                foreach (var operand in instructions[i].Operands.Select(selector: a => a.Index).Distinct()) { readers[operand].Add(item: i); }
            }
            foreach (var output in bindings.Where(predicate: b => (b.Phase == phase))) { masks[output.Value.Index] |= (1u << ((int)OutputIndex(phase, output.Name))); }
            for (var i = 0; (i < count); i++) { remaining[i] = (readers[i].Count + ((masks[i] != 0) ? 1 : 0)); }
            var allocated = new List<SdfShadeInstruction>();
            var protectedValues = new HashSet<int>();

            for (var cursor = 0; (cursor < count); cursor++) {
                if (masks[cursor] != 0) { _ = Ensure(cursor, write: true); }
            }

            // An operand an instruction still being gathered holds stays put; it is evicted first once free.
            void Release(int index) {
                if ((slots[index] >= 0) && !protectedValues.Contains(item: index)) { owners[slots[index]] = -1; slots[index] = -1; }
            }
            // The reads a value still owes: its readers not yet emitted, and those emitted that are themselves still
            // wanted, since one of those evicted is computed again from this value.
            int Owed(int index) {
                var owed = remaining[index];

                foreach (var reader in readers[index]) {
                    if (emitted[reader] && (remaining[reader] > 0)) { owed++; }
                }
                return owed;
            }
            bool Wanted(int index) => (Owed(index: index) > 0);
            // What computing a value again would cost as the registers stand: its own work, and the same of each operand
            // no register holds. One table serves a whole choice of victim, during which no register changes hands.
            long Recompute(int index) {
                if (recompute.TryGetValue(key: index, value: out var known)) { return known; }
                var total = ((long)work[index]);

                recompute[index] = total;
                foreach (var operand in instructions[index].Operands) {
                    if ((slots[operand.Index] < 0) && recompute.TryAdd(key: operand.Index, value: 0L)) {
                        recompute.Remove(key: operand.Index);
                        total += Recompute(index: operand.Index);
                    } else if (slots[operand.Index] < 0) {
                        total += recompute[operand.Index];
                    }
                }
                total = Math.Min(val1: total, val2: (1L << 20));
                recompute[index] = total;
                return total;
            }
            int NextRead(int index) {
                var readersOf = readers[index];

                while ((nextReader[index] < readersOf.Count) && emitted[readersOf[nextReader[index]]]) { nextReader[index]++; }
                return ((nextReader[index] < readersOf.Count) ? readersOf[nextReader[index]] : int.MaxValue);
            }
            int Ensure(int index, bool write) {
                if ((slots[index] >= 0) && !write) { return slots[index]; }
                if (allocated.Count >= MaxOps) { Fail(code: "PUCK129", message: "Shade rematerialization exceeds its instruction capacity."); }
                var instruction = instructions[index];
                var newlyProtected = new List<int>();
                var operands = new SdfShadeOperand[instruction.Operands.Count];

                foreach (var a in Enumerable.Range(0, operands.Length).OrderByDescending(keySelector: a => pressure[instruction.Operands[a].Index])) {
                    var operand = instruction.Operands[a];

                    operands[a] = new(index: Ensure(operand.Index, write: false), type: operand.Type);
                    if (protectedValues.Add(item: operand.Index)) { newlyProtected.Add(item: operand.Index); }
                }
                // A source can become the destination: the interpreter reads all operands before writing it.
                foreach (var item in newlyProtected) { protectedValues.Remove(item: item); }
                var first = !emitted[index];

                emitted[index] = true;
                foreach (var operand in instruction.Operands.Select(selector: a => a.Index).Distinct()) {
                    if (first) { remaining[operand]--; }
                    if (!Wanted(index: operand)) { Release(index: operand); }
                }
                var slot = ((slots[index] >= 0) ? slots[index] : Array.IndexOf(array: owners, value: -1));

                if (slot < 0) {
                    recompute.Clear();
                    slot = Enumerable.Range(count: MaxRegisters, start: 0).Where(predicate: s => !protectedValues.Contains(item: owners[s]))
                        .OrderBy(keySelector: s => (Wanted(index: owners[s]) ? 1 : 0))
                        .ThenBy(keySelector: s => System.Numerics.BitOperations.Log2(value: (((ulong)Recompute(index: owners[s])) * ((ulong)Math.Max(val1: 1, val2: Owed(index: owners[s]))))))
                        .ThenByDescending(keySelector: s => NextRead(index: owners[s]))
                        .DefaultIfEmpty(defaultValue: -1).First();
                    if (slot < 0) { Fail(code: "PUCK129", message: $"Shade expression needs more than {MaxRegisters} simultaneously held operands."); }
                    slots[owners[slot]] = -1;
                }
                owners[slot] = index; slots[index] = slot; outputSlots[index] = slot;
                if (allocated.Count >= MaxOps) { Fail(code: "PUCK129", message: "Shade rematerialization exceeds its instruction capacity."); }
                allocated.Add(item: new(instruction.Op, new(index: slot, type: instruction.Result.Type), operands, instruction.Immediate, (write ? masks[index] : 0u)));
                if (write) { remaining[index]--; }
                if (write && !Wanted(index: index)) { Release(index: index); }
                return slot;
            }
            for (var binding = 0; (binding < bindings.Count); binding++) {
                var output = bindings[binding];

                if (output.Phase == phase) { bindings[binding] = output with { Value = new(index: outputSlots[output.Value.Index], type: output.Value.Type) }; }
            }
            return allocated.ToArray();
        }
        private void AddVector(System.Numerics.Vector4 vector) => m_constants.AddRange(collection: [
            BitConverter.SingleToUInt32Bits(value: vector.X), BitConverter.SingleToUInt32Bits(value: vector.Y),
            BitConverter.SingleToUInt32Bits(value: vector.Z), BitConverter.SingleToUInt32Bits(value: vector.W)]);
        private Node Lower(SdfShadeExpression expression, SdfShadePhase phase, int depth) {
            if ((expression is null) || (expression.Op is null)) { Fail(code: "PUCK127", message: "A shade expression requires an operation."); }
            if ((depth > 128) || (++m_visits > 100000)) { Fail(code: "PUCK129", message: "Shade expression expansion exceeds its capacity."); }
            // A height lowers over the variable of its point's type, so it has a cache of its own per type: the same
            // expression read under another point type is another graph.
            var cache = ((m_variable is { } variable) ? VariableCache(phase: phase, type: variable.Type) : m_expressionCache[((int)phase)]);

            if (cache.TryGetValue(key: expression, value: out var cached)) { return cached; }
            if (expression.Op == "value") {
                return (m_values.GetValueOrDefault(key: (phase, (expression.Name ?? "")))
                    ?? throw new SdfShadeException(code: "PUCK128", message: $"Shade value '{expression.Name}' is undefined in {phase}."));
            }
            if (expression.Op == "variable") {
                return (m_variable ?? throw new SdfShadeException(code: "PUCK126", message: "A shade 'variable' is read only inside a gradient's height."));
            }
            if (expression.Op == "gradient") {
                var gradient = LowerGradient(depth: depth, expression: expression, phase: phase);

                cache[expression] = gradient;
                return gradient;
            }
            var info = (SdfShadeOps.Table.FirstOrDefault(predicate: o => (o.Name == expression.Op))
                ?? throw new SdfShadeException(code: "PUCK126", message: $"Unknown shade operation '{expression.Op}'."));

            if (!info.Evaluators.HasFlag(flag: SdfShadeEvaluators.Presentation)) { Fail(code: "PUCK126", message: $"'{info.Name}' is a spatial operation: a placement program reads it, a shade program cannot."); }
            var args = (expression.Arguments ?? []).Select(selector: a => Lower(depth: (depth + 1), expression: a, phase: phase)).ToArray();

            if (args.Length != info.Arity) { Fail(code: "PUCK127", message: $"'{info.Name}' takes {info.Arity} operands."); }
            var immediate = 0U;
            uint[] bits = [];
            SdfPaintShape? shape = null;
            SdfShadeType type;

            switch (info.Op) {
                case SdfShadeOp.Constant:
                    bits = (expression.Bits ?? []).ToArray(); ValidateBits(expression.Type, bits); type = expression.Type; break;
                case SdfShadeOp.Parameter:
                    var slot = source.Parameters.ToList().FindIndex(match: p => (p.Name == expression.Name));
                    if (slot < 0) { Fail(code: "PUCK128", message: $"Undefined shade parameter '{expression.Name}'."); }
                    immediate = ((uint)slot); type = source.Parameters[slot].Type; break;
                case SdfShadeOp.Input:
                    var input = SdfShadeOps.Inputs.ToList().FindIndex(match: i => (i.Name == expression.Name));
                    if (input < 0) { Fail(code: "PUCK126", message: $"Unknown shade stamp member '{expression.Name}'."); }
                    var field = SdfShadeOps.Inputs[input];
                    if (field.AfterSurface && (phase == SdfShadePhase.Surface)) {
                        var material = $"material.{field.Name[(field.Name.IndexOf(value: '.') + 1)..]}";

                        Fail(code: "PUCK126", message: $"'{field.Name}' is available after the surface phase.{(SdfShadeOps.Inputs.Any(predicate: i => (i.Name == material)) ? $" Read '{material}' in the surface phase." : string.Empty)}");
                    }
                    if ((field.Phase is { } required) && (phase != required)) { Fail(code: "PUCK126", message: $"'{field.Name}' is available only in {required}."); }
                    if ((phase == SdfShadePhase.Particle) && (field.Phase is null) && !SdfShadeOps.ReadsAnywhere(name: field.Name)) {
                        Fail(code: "PUCK126", message: $"'{field.Name}' describes a surface, which a particle has none of.");
                    }
                    type = field.Type; immediate = ((uint)input); break;
                case SdfShadeOp.Component:
                    if (!uint.TryParse(expression.Name, NumberStyles.None, CultureInfo.InvariantCulture, out immediate) || (immediate >= SdfShadeOps.Width(type: args[0].Type))) {
                        Fail(code: "PUCK127", message: "Component is outside its typed vector.");
                    }
                    type = (SdfShadeOps.IsUInt(type: args[0].Type) ? SdfShadeType.UInt : SdfShadeType.Float); break;
                case SdfShadeOp.Field:
                case SdfShadeOp.FieldGradient:
                case SdfShadeOp.Lane:
                    if (string.IsNullOrWhiteSpace(value: expression.Name)) { Fail(code: "PUCK127", message: ((info.Op == SdfShadeOp.Lane) ? "A lane read names its lane." : "A field read names its row.")); }
                    immediate = SdfShadeOps.NameKey(name: expression.Name!);
                    if (m_fieldNames.TryGetValue(key: immediate, value: out var named) && (named != expression.Name)) {
                        Fail(code: "PUCK127", message: $"The reads by name '{named}' and '{expression.Name}' share a key; rename one.");
                    }
                    m_fieldNames[immediate] = expression.Name!;
                    type = TypeOf(info.Op, args.Select(selector: a => a.Type).ToArray()); break;
                case SdfShadeOp.CellsGradient:
                    if (!uint.TryParse(expression.Name, NumberStyles.None, CultureInfo.InvariantCulture, out immediate) || (immediate > 1u)) {
                        Fail(code: "PUCK127", message: "cellsGradient names its channel: 0 for F1, 1 for F2 - F1.");
                    }
                    type = TypeOf(info.Op, args.Select(selector: a => a.Type).ToArray()); break;
                case SdfShadeOp.Shape:
                    type = TypeOf(info.Op, args.Select(selector: a => a.Type).ToArray());
                    try {
                        var descriptor = (expression.Shape ?? throw new SdfShadeException(code: "PUCK127", message: "shape requires a structural descriptor.")).Canonicalize();

                        expression = expression with { Shape = descriptor };
                        shape = descriptor.Capture();
                    } catch (ArgumentException error) { throw new SdfShadeException(code: "PUCK127", message: error.Message); }
                    var shapeWords = new List<uint> { ((uint)shape.Type) };
                    foreach (var v in new[] { shape.Data0At(tableVector: 0), shape.Data1, new System.Numerics.Vector4(value: shape.Scale, w: 0),
                        new System.Numerics.Vector4(value: shape.Bound.Center, w: (shape.Bound.IsUnbounded ? 1f : 0f)), new System.Numerics.Vector4(value: shape.Bound.HalfExtents, w: 0f),
                        new System.Numerics.Vector4(shape.Rotation.X, shape.Rotation.Y, shape.Rotation.Z, shape.Rotation.W) }) {
                        shapeWords.AddRange(collection: [BitConverter.SingleToUInt32Bits(value: v.X), BitConverter.SingleToUInt32Bits(value: v.Y), BitConverter.SingleToUInt32Bits(value: v.Z), BitConverter.SingleToUInt32Bits(value: v.W)]);
                    }
                    shapeWords.AddRange(collection: shape.Table.Select(selector: BitConverter.SingleToUInt32Bits)); bits = shapeWords.ToArray(); break;
                default: type = TypeOf(info.Op, args.Select(selector: a => a.Type).ToArray()); break;
            }
            var node = Make(info.Op, type, args, immediate, bits, shape);

            if (expression.Shape is { } definition) {
                m_shapeDefinitions.TryAdd(key: node.Key, value: definition with {
                    Profile = ((definition.Profile is { Vertices: { } vertices } profile)
                        ? profile with { Vertices = Array.AsReadOnly(array: vertices.ToArray()) } : definition.Profile),
                });
            }
            cache[expression] = node;
            return node;
        }
        // The one door every node passes, whether lowered from source or written by the differentiator: commutative
        // operands sort, a constant select picks its arm, exact arithmetic folds, a component of a literal vector
        // construction is that operand, and equal nodes share one instance by key.
        private Node Make(SdfShadeOp op, SdfShadeType type, Node[] args, uint immediate = 0, uint[]? bits = null, SdfPaintShape? shape = null) {
            bits ??= [];
            if (SdfShadeOps.Get(op: op).Commutative && (args[0].Key > args[1].Key)) { (args[0], args[1]) = (args[1], args[0]); }
            if ((op == SdfShadeOp.Select) && (args[0].Op == SdfShadeOp.Constant)) {
                return ((BitConverter.UInt32BitsToSingle(value: args[0].Bits[0]) == 0f) ? args[2] : args[1]);
            }
            if ((op == SdfShadeOp.Component) && (args[0].Op is SdfShadeOp.Vector2 or SdfShadeOp.Vector3 or SdfShadeOp.Vector4)) { return args[0].Args[immediate]; }
            if ((op is SdfShadeOp.Vector2 or SdfShadeOp.Vector3 or SdfShadeOp.Vector4) && (args[0] is { Op: SdfShadeOp.Component } first) &&
                (first.Args[0].Type == type) && args.Select(selector: static (a, i) => ((a.Op == SdfShadeOp.Component) && (a.Immediate == ((uint)i)))).All(predicate: static x => x) &&
                args.All(predicate: a => ReferenceEquals(objA: a.Args[0], objB: first.Args[0]))) {
                return first.Args[0];
            }
            if (Fold(args: args, bits: out var folded, immediate: immediate, op: op, type: type)) {
                op = SdfShadeOp.Constant; bits = folded; args = []; immediate = 0;
            }
            var key = Key(op, type, immediate, bits, KeysOf(args: args));

            return m_nodes.Intern(key, (Op: op, Type: type, Args: args, Bits: bits, Immediate: immediate, Shape: shape), static (interned, made) => new(Args: made.Args, Bits: made.Bits, Immediate: made.Immediate, Key: interned, Op: made.Op, Shape: made.Shape, Type: made.Type));
        }
        // Makes an ordinary op typed from its operands.
        private Node Make(SdfShadeOp op, params Node[] args) => Make(op, TypeOf(op, args.Select(selector: static a => a.Type).ToArray()), args);
    }

    private static readonly string[][] OutputNames = [
        ["albedo", "roughness", "metal", "specular", "coat", "sheen", "wrap", "fill", "emissive", "normal", "reveal"],
        ["diffuse", "rim", "specular", "attenuation", "line"], ["color", "line"], ["color", "coverage"], ["light"],
    ];

    /// <summary>The largest named output set of any phase, used by the shared generator.</summary>
    public static int OutputCapacity => OutputNames.Max(selector: static names => names.Length);

    /// <summary>Returns the required output type, refusing a name outside its phase.</summary>
    public static SdfShadeType OutputType(SdfShadePhase phase, string name) {
        _ = OutputIndex(name: name, phase: phase);
        return (((name is "albedo" or "fill" or "normal" or "diffuse" or "rim" or "color") ||
            ((phase == SdfShadePhase.Light) && (name == "specular")) || ((phase == SdfShadePhase.Particle) && (name == "light")))
            ? SdfShadeType.Float3 : SdfShadeType.Float);
    }
    /// <summary>Returns the outputs the program assigns in a phase, one bit an output in the phase's output order (a light
    /// phase's diffuse, rim, specular and attenuation): the default terms the stage leaves out because the phase
    /// replaces them.</summary>
    /// <param name="phase">The phase.</param>
    /// <returns>The mask, zero for a phase the program does not author.</returns>
    public uint AssignedOutputs(SdfShadePhase phase) => AssignedOutputs(outputs: Outputs, phase: phase);

    private static uint AssignedOutputs(IEnumerable<SdfShadeBinding> outputs, SdfShadePhase phase) =>
        outputs.Where(predicate: o => (o.Phase == phase)).Aggregate(seed: 0u, func: (mask, o) => mask | (1u << ((int)OutputIndex(phase: phase, name: o.Name))));

    /// <summary>Returns an output's position in its phase's output order, the slot the stage reads it from.</summary>
    /// <param name="phase">The phase.</param>
    /// <param name="name">The output's name.</param>
    /// <returns>The position.</returns>
    /// <exception cref="SdfShadeException"><paramref name="name"/> is no output of <paramref name="phase"/>.</exception>
    public static uint OutputIndex(SdfShadePhase phase, string name) {
        if (((uint)phase) >= OutputNames.Length) { Fail(code: "PUCK126", message: "Unknown shade phase."); }
        var index = Array.IndexOf(array: OutputNames[((int)phase)], value: name);

        if (index < 0) { Fail(code: "PUCK126", message: $"Unknown {phase} output '{name}'."); }
        return ((uint)index);
    }

    private static void ValidateBits(SdfShadeType type, IReadOnlyList<uint>? bits) {
        if (bits is null) { Fail(code: "PUCK127", message: "Literal or parameter bits are required."); }
        if (bits.Count != SdfShadeOps.Width(type: type)) { Fail(code: "PUCK127", message: "Literal or parameter has the wrong typed width."); }
        // Source constants and parameters are finite. IEEE exceptional results may arise inside arithmetic.
        if (!SdfShadeOps.IsUInt(type: type) && bits.Any(predicate: b => !float.IsFinite(f: BitConverter.UInt32BitsToSingle(value: b)))) {
            Fail(code: "PUCK127", message: "Authored shade constants and parameters must be finite.");
        }
    }
    private static void RequireRange(uint length, uint start, uint count) {
        if (!ContainsRange(length: count, offset: start, sliceLength: length)) { Fail(code: "PUCK127", message: "Shade operand escapes its own slice."); }
    }
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Fail(string code, string message) => throw new SdfShadeException(code: code, message: message);
}
