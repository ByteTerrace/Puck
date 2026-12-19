using System.Runtime.InteropServices;
using Puck.Formats;

namespace Puck.SpirV;

/// <summary>A rule every emitted module obeys, with where it comes from: a spec rule, or the driver defect it keeps
/// the output clear of. Device lowerings (how an operation is expressed for a feature level) live in lowering; these
/// are the checks on what any lowering may emit, kept apart (Shokado's idea 2: gen_option.inl against gen_quirk.inl).</summary>
public sealed record GpuRule(string Name, string Source, string Fix);

/// <summary>
/// Rechecks a SPIR-V module word by word after emission (Shokado's idea 2: "recheck emitted instructions even after a
/// legal transformation"), through the one opcode table, against spec/frame.md §2's subset. It covers what
/// <c>spirv-val</c> accepts but the subset forbids (calls, signed remainder, unproved division and shifts, dynamically
/// indexed local arrays) and some of what <c>spirv-val</c> also checks (the header, the interface list), so the gate
/// holds where <c>spirv-val</c> is absent. A module that breaks a rule is refused with <c>FRM01</c>.
/// </summary>
public static class GpuRules {
    public static IReadOnlyList<GpuRule> Rules { get; } = [
        new("header", "SPIR-V 1.6 §2.3 and spec/frame.md §2", "emit a complete SPIR-V 1.6 module with Shader alone and Logical GLSL450"),
        new("known-opcode", "Ops.Table and spec/frame.md §2", "emit an opcode and operands matching the subset table"),
        new("one-entry", "spec/frame.md §2", "emit one vertex, fragment or compute entry named main"),
        new("call-free", "spec/frame.md §2 and docs/upstream/nvidia-vulkan-spirv-defects.md", "inline every function into main"),
        new("no-signed-remainder", "spec/frame.md §2 and choice 17", "prove the operands non-negative and use unsigned remainder"),
        new("proved-division", "spec/frame.md §2 and spec/arithmetic.md §3", "divide by a non-zero constant, excluding signed -1, or by the greater of a value and a positive constant"),
        new("proved-shift", "spec/frame.md §2 and spec/arithmetic.md §3", "use a constant shift count from 0 to 31, or one a constant masks to that"),
        new("no-dynamic-local-array", "spec/frame.md §2", "index Function-storage arrays with in-range constants"),
        new("interface-complete", "SPIR-V 1.4+ OpEntryPoint and spec/frame.md §2", "list every referenced global in the entry interface"),
        new("stage-legal", "Ops.Table execution models", "emit instructions legal for this stage"),
    ];

    /// <summary>Checks a module's bytes; throws <c>FRM01</c> naming the first rule it breaks.</summary>
    public static void Check(ReadOnlySpan<byte> blob) {
        var hash = Digest.Of(blob);
        void Fail(string name, string detail) {
            var rule = Rules.Single(r => r.Name == name);
            throw new Refusal("FRM01", $"SPIR-V {hash} fails the GPU rule {name}: {detail} ({rule.Source}); {rule.Fix}");
        }
        if (blob.Length % 4 != 0 || blob.Length < 20) {
            Fail("header", $"{blob.Length} bytes is not a whole number of words holding a header");
        }
        var w = MemoryMarshal.Cast<byte, uint>(blob).ToArray();
        if (w[0] != 0x07230203 || w[1] != 0x00010600 || w[4] != 0) {
            Fail("header", $"magic {w[0]:x8}, version {w[1]:x8}, schema {w[4]}; expected 07230203, SPIR-V 1.6 (00010600) and schema 0");
        }
        var insts = new List<(OpInfo Info, int At, int Count)>();
        for (var at = 5; at < w.Length;) {
            var count = (int)(w[at] >> 16);
            var op = (ushort)(w[at] & 0xFFFF);
            if (count == 0 || at + count > w.Length) {
                Fail("header", $"the instruction at word {at} has word count {count}, past the module's end");
            }
            var info = Ops.Find(op);
            if (info is null) {
                Fail("known-opcode", $"opcode {op} at word {at} is not in the subset's opcode table");
            }
            try {
                Ops.Operands(info!, w.AsSpan(at + 1, count - 1));
            } catch (FormatException e) {
                Fail("known-opcode", $"{info!.Name} at word {at}: {e.Message}");
            }
            insts.Add((info!, at, count));
            at += count;
        }
        ReadOnlySpan<uint> Words(int i) => w.AsSpan(insts[i].At + 1, insts[i].Count - 1);

        var caps = insts.Select((x, i) => (x, i)).Where(p => p.x.Info.Code == Ops.Capability).Select(p => Words(p.i)[0]).ToList();
        if (caps.Count != 1 || caps[0] != 1) {
            Fail("header", $"capabilities [{string.Join(", ", caps)}]; the subset declares Shader (1) alone");
        }
        var models = insts.Select((x, i) => (x, i)).Where(p => p.x.Info.Code == Ops.MemoryModel).Select(p => (Words(p.i)[0], Words(p.i)[1])).ToList();
        if (models.Count != 1 || models[0] != (0u, 1u)) {
            Fail("header", "the memory model is not one OpMemoryModel Logical GLSL450");
        }
        var entries = insts.Select((x, i) => i).Where(i => insts[i].Info.Code == Ops.EntryPoint).ToList();
        if (entries.Count != 1) {
            Fail("one-entry", $"{entries.Count} entry points");
        }
        var entry = Ops.Operands(insts[entries[0]].Info, Words(entries[0]));
        var name = Assembler.String("main");
        var nameWords = entry.Where(o => o.Kind == Word.String).Select(o => o.Value).ToArray();
        if (!nameWords.SequenceEqual(name)) {
            Fail("one-entry", "the entry point is not named main");
        }
        var model = entry[0].Value;
        var stage = model switch { 0 => Stages.Vertex, 4 => Stages.Fragment, 5 => Stages.Compute, _ => (Stages)0 };
        if (stage == 0) {
            Fail("one-entry", $"execution model {model} is not vertex, fragment or GLCompute");
        }
        var iface = entry.Where(o => o.Kind == Word.Id).Skip(1).Select(o => o.Value).ToHashSet();

        var functions = insts.Count(x => x.Info.Code == Ops.Function);
        if (functions != 1) {
            Fail("call-free", $"{functions} functions");
        }
        var constants = new Dictionary<uint, uint[]>();
        bool Counts(uint id) => constants.TryGetValue(id, out var lanes) && lanes.Length > 0 && lanes.All(l => l < 32);
        var masked = new HashSet<uint>();
        var (apart, unsigned) = (new HashSet<uint>(), new HashSet<uint>());  // on one side of zero: as signed numbers, and as unsigned ones
        bool Lies(uint id, Func<int, bool> where) => constants.TryGetValue(id, out var lanes) && lanes.Length > 0 && lanes.All(l => where((int)l));
        var aggregates = new Dictionary<uint, int>();
        var localPointerTypes = new Dictionary<uint, uint>();
        var localPointees = new Dictionary<uint, uint>();
        var globals = new HashSet<uint>();
        var inFunction = false;
        for (var i = 0; i < insts.Count; i++) {
            var (info, at, _) = insts[i];
            var o = Words(i);
            switch (info.Code) {
                case Ops.Function:
                    inFunction = true;
                    continue;
                case Ops.FunctionEnd:
                    inFunction = false;
                    continue;
                case Ops.Constant:
                    constants[o[1]] = o.Length == 3 ? [o[2]] : [];
                    break;
                case Ops.ConstantComposite:
                    constants[o[1]] = [.. o[2..].ToArray().SelectMany(p => constants.TryGetValue(p, out var l) ? l : [])];
                    break;
                case Ops.TypeArray or Ops.TypeStruct:
                    aggregates[o[0]] = i;
                    break;
                case Ops.TypePointer when o[1] == 7: // Function
                    localPointerTypes[o[0]] = o[2];
                    break;
                case Ops.Variable when o[2] != 7:
                    globals.Add(o[1]);
                    break;
                case Ops.Variable or Ops.AccessChain or Ops.InBoundsAccessChain:
                    if (localPointerTypes.TryGetValue(o[0], out var pointee)) {
                        localPointees[o[1]] = pointee;
                    }
                    break;
            }
            if (!inFunction) {
                continue;
            }
            if ((info.Stages & stage) == 0) {
                Fail("stage-legal", $"{info.Name} at word {at} is not allowed in a {stage.ToString().ToLowerInvariant()} entry");
            }
            switch (info.Code) {
                case Ops.FunctionCall:
                    Fail("call-free", $"OpFunctionCall at word {at}");
                    break;
                case Ops.BitwiseAnd when Counts(o[2]) || Counts(o[3]):
                    masked.Add(o[1]);
                    break;
                case Ops.ExtInst when o[3] is Glsl450.SMax && (Lies(o[4], l => l > 0) || Lies(o[5], l => l > 0)) || o[3] is Glsl450.SMin && (Lies(o[4], l => l < -1) || Lies(o[5], l => l < -1)):
                    apart.Add(o[1]);
                    break;
                case Ops.ExtInst when o[3] is Glsl450.UMax && (Lies(o[4], l => l != 0) || Lies(o[5], l => l != 0)):
                    unsigned.Add(o[1]);
                    break;
                case Ops.CompositeConstruct when o[2..].ToArray() is var parts && (parts.All(apart.Contains) || parts.All(unsigned.Contains) || parts.All(masked.Contains)):
                    (apart.Contains(parts[0]) ? apart : unsigned.Contains(parts[0]) ? unsigned : masked).Add(o[1]);
                    break;
                case Ops.Bitcast when apart.Contains(o[2]):
                    unsigned.Add(o[1]);
                    break;
                case Ops.SRem or Ops.SMod:
                    Fail("no-signed-remainder", $"{info.Name} at word {at}");
                    break;
                case Ops.SDiv or Ops.UDiv or Ops.UMod: {
                    var ok = constants.TryGetValue(o[3], out var lanes) && lanes.Length > 0 && lanes.All(l => l != 0 && (info.Code != Ops.SDiv || l != uint.MaxValue)) || (info.Code == Ops.SDiv ? apart : unsigned).Contains(o[3]);
                    if (!ok) {
                        Fail("proved-division", $"{info.Name} at word {at} divides by %{o[3]}, which is no constant but zero{(info.Code == Ops.SDiv ? " and -1" : "")}, nor kept from it by one");
                    }
                    break;
                }
                case Ops.ShiftLeftLogical or Ops.ShiftRightLogical or Ops.ShiftRightArithmetic: {
                    if (!Counts(o[3]) && !masked.Contains(o[3])) {
                        Fail("proved-shift", $"{info.Name} at word {at} shifts by %{o[3]}, which is not a constant in [0, 31], nor masked by one");
                    }
                    break;
                }
                case Ops.AccessChain or Ops.InBoundsAccessChain when localPointees.TryGetValue(o[2], out var type):
                    // SPIR-V OpAccessChain walks the base pointer's type, one aggregate per index.
                    // A struct member can itself be an array, reached in this chain or a later one.
                    foreach (var index in o[3..]) {
                        if (!aggregates.TryGetValue(type, out var decl)) {
                            break;
                        }
                        var aggregate = Words(decl);
                        if (!constants.TryGetValue(index, out var value) || value.Length != 1) {
                            Fail("no-dynamic-local-array", $"{info.Name} at word {at} indexes local type %{type} with non-constant %{index}");
                            break;
                        }
                        if (insts[decl].Info.Code == Ops.TypeArray) {
                            if (!constants.TryGetValue(aggregate[2], out var length) || length.Length != 1 || value[0] >= length[0]) {
                                Fail("no-dynamic-local-array", $"{info.Name} at word {at} cannot prove index {value[0]} below the length of local array %{type}");
                            }
                            type = aggregate[1];
                        } else if (value[0] < aggregate.Length - 1) {
                            type = aggregate[1 + (int)value[0]];
                        } else {
                            Fail("no-dynamic-local-array", $"{info.Name} at word {at} selects missing member {value[0]} of local struct %{type}");
                        }
                    }
                    break;
            }
            foreach (var (kind, value) in Ops.Operands(info, o)) {
                if (kind == Word.Id && globals.Contains(value) && !iface.Contains(value)) {
                    Fail("interface-complete", $"{info.Name} at word {at} references the global %{value}, which the entry point's interface does not list");
                }
            }
        }
    }
}
