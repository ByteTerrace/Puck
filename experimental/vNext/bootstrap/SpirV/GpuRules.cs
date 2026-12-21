using System.Runtime.InteropServices;
using Puck.Formats;

namespace Puck.SpirV;

/// <summary>Describes a post-emission validation rule enforced on every generated SPIR-V module.</summary>
public sealed record GpuRule(string Name, string Source, string Fix);

/// <summary>
/// Validates an assembled SPIR-V module word by word against the supported subset through <see cref="Ops"/>.
/// </summary>
/// <remarks>
/// Checks for calls, signed remainder, missing division and shift proofs, and dynamic local array indexing.
/// Checks headers and interfaces even when spirv-val is available. Device-specific lowering stays separate.
/// </remarks>
public static class GpuRules {
    public static IReadOnlyList<GpuRule> Rules { get; } = [
        new("header", "SPIR-V 1.6 §2.3 and spec/frame.md §2", "Emit SPIR-V 1.6 with `Shader` and optional `Int64` and `Logical GLSL450` memory model"),
        new("known-opcode", "Ops.Table and spec/frame.md §2", "Match the opcode and operands to `Ops.Table`"),
        new("one-entry", "spec/frame.md §2", "Emit one vertex, fragment or compute entry named `main`"),
        new("call-free", "spec/frame.md §2 and docs/upstream/nvidia-vulkan-spirv-defects.md", "Emit one function and inline all calls into `main`"),
        new("no-signed-remainder", "spec/frame.md §2 and choice 17", "Use unsigned remainder only after proving both operands nonnegative"),
        new("proved-division", "spec/frame.md §2 and spec/arithmetic.md §3", "Use a nonzero constant or a recognized min/max bound. For signed division exclude `-1` too"),
        new("proved-shift", "spec/frame.md §2 and spec/arithmetic.md §3", "Use a constant count in the bit width or mask the count with a constant in that range"),
        new("no-dynamic-local-array", "spec/frame.md §2", "Use constant in-range indices for local arrays and structs"),
        new("interface-complete", "SPIR-V 1.4+ OpEntryPoint and spec/frame.md §2", "List all referenced globals in the entry point interface"),
        new("stage-legal", "Ops.Table execution models", "Use instructions allowed for this shader stage"),
    ];

    /// <summary>Validates <paramref name="blob"/> and throws <c>FRM01</c> on the first violated rule.</summary>
    public static void Check(ReadOnlySpan<byte> blob) {
        var hash = Digest.Of(blob);
        void Fail(string name, string detail) {
            var rule = Rules.Single(r => r.Name == name);
            throw new Refusal("FRM01", $"Shader `{hash}` failed GPU rule `{name}`\n{detail} ({rule.Source}). {rule.Fix}.");
        }
        if (blob.Length % 4 != 0 || blob.Length < 20) {
            Fail("header", $"Module size `{blob.Length}` must be a multiple of 4 bytes and at least 20 bytes");
        }
        var w = MemoryMarshal.Cast<byte, uint>(blob).ToArray();
        if (w[0] != 0x07230203 || w[1] != 0x00010600 || w[4] != 0) {
            Fail("header", $"Found magic `{w[0]:x8}`, version `{w[1]:x8}` and schema `{w[4]}`. Expected `07230203`, `00010600` and `0`");
        }
        var insts = new List<(OpInfo Info, int At, int Count)>();
        for (var at = 5; at < w.Length;) {
            var count = (int)(w[at] >> 16);
            var op = (ushort)(w[at] & 0xFFFF);
            if (count == 0 || at + count > w.Length) {
                Fail("header", $"Instruction at word `{at}` has zero length or extends past the module (word count `{count}`)");
            }
            var info = Ops.Find(op);
            if (info is null) {
                Fail("known-opcode", $"Unknown opcode `{op}` at word `{at}`");
            }
            try {
                Ops.Operands(info!, w.AsSpan(at + 1, count - 1));
            } catch (FormatException e) {
                Fail("known-opcode", $"Invalid `{info!.Name}` at word `{at}`. {e.Message}");
            }
            insts.Add((info!, at, count));
            at += count;
        }
        ReadOnlySpan<uint> Words(int i) => w.AsSpan(insts[i].At + 1, insts[i].Count - 1);

        var caps = insts.Select((x, i) => (x, i)).Where(p => p.x.Info.Code == Ops.Capability).Select(p => Words(p.i)[0]).ToList();
        if (caps is not ([1] or [1, 11]) || caps.Contains(11) != insts.Any(x => x.Info.Code == Ops.TypeInt && w[x.At + 2] == 64)) {
            Fail("header", $"Expected `Shader` (1) and `Int64` (11) exactly when using 64-bit integers, found [{string.Join(", ", caps)}]");
        }
        var models = insts.Select((x, i) => (x, i)).Where(p => p.x.Info.Code == Ops.MemoryModel).Select(p => (Words(p.i)[0], Words(p.i)[1])).ToList();
        if (models.Count != 1 || models[0] != (0u, 1u)) {
            Fail("header", "Expected exactly one `OpMemoryModel Logical GLSL450`");
        }
        var entries = insts.Select((x, i) => i).Where(i => insts[i].Info.Code == Ops.EntryPoint).ToList();
        if (entries.Count != 1) {
            Fail("one-entry", $"Expected one entry point, found `{entries.Count}`");
        }
        var entry = Ops.Operands(insts[entries[0]].Info, Words(entries[0]));
        var name = Assembler.String("main");
        var nameWords = entry.Where(o => o.Kind == Word.String).Select(o => o.Value).ToArray();
        if (!nameWords.SequenceEqual(name)) {
            Fail("one-entry", "Expected entry point name `main`");
        }
        var model = entry[0].Value;
        var stage = model switch { 0 => Stages.Vertex, 4 => Stages.Fragment, 5 => Stages.Compute, _ => (Stages)0 };
        if (stage == 0) {
            Fail("one-entry", $"Unsupported execution model `{model}`");
        }
        var iface = entry.Where(o => o.Kind == Word.Id).Skip(1).Select(o => o.Value).ToHashSet();

        var functions = insts.Count(x => x.Info.Code == Ops.Function);
        if (functions != 1) {
            Fail("call-free", $"Expected one function, found `{functions}`");
        }
        var constants = new Dictionary<uint, ulong[]>();
        var widths = new Dictionary<uint, int>();
        int Mask(uint id) => constants.TryGetValue(id, out var lanes) && lanes.Length > 0 && lanes.Max() < 64 ? (int)lanes.Max() : int.MaxValue;
        var masked = new Dictionary<uint, int>();
        var (apart, unsigned) = (new HashSet<uint>(), new HashSet<uint>());  // Proven non-zero values: signed (apart from 0/-1) and unsigned.
        bool Lies(uint id, Func<long, bool> where) => constants.TryGetValue(id, out var lanes) && lanes.Length > 0 && lanes.All(l => where(widths.GetValueOrDefault(id) == 64 ? (long)l : (int)l));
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
                case Ops.TypeInt:
                    widths[o[0]] = (int)o[1];
                    break;
                case Ops.TypeVector:
                    widths[o[0]] = widths.GetValueOrDefault(o[1]);
                    break;
                case Ops.Constant:
                    widths[o[1]] = widths.GetValueOrDefault(o[0]);
                    constants[o[1]] = o.Length == 3 ? [o[2]] : o.Length == 4 ? [o[2] | ((ulong)o[3] << 32)] : [];
                    break;
                case Ops.ConstantComposite:
                    widths[o[1]] = widths.GetValueOrDefault(o[0]);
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
                Fail("stage-legal", $"`{info.Name}` at word `{at}` is invalid in a `{stage.ToString().ToLowerInvariant()}` entry");
            }
            switch (info.Code) {
                case Ops.FunctionCall:
                    Fail("call-free", $"Unexpected `OpFunctionCall` at word `{at}`");
                    break;
                case Ops.BitwiseAnd:
                    masked[o[1]] = Math.Min(Mask(o[2]), Mask(o[3]));
                    break;
                case Ops.ExtInst when o[3] is Glsl450.SMax && (Lies(o[4], l => l > 0) || Lies(o[5], l => l > 0)) || o[3] is Glsl450.SMin && (Lies(o[4], l => l < -1) || Lies(o[5], l => l < -1)):
                    apart.Add(o[1]);
                    break;
                case Ops.ExtInst when o[3] is Glsl450.UMax && (Lies(o[4], l => l != 0) || Lies(o[5], l => l != 0)):
                    unsigned.Add(o[1]);
                    break;
                case Ops.CompositeConstruct when o[2..].ToArray() is var parts && (parts.All(apart.Contains) || parts.All(unsigned.Contains) || parts.All(masked.ContainsKey)):
                    if (parts.All(masked.ContainsKey)) masked[o[1]] = parts.Max(k => masked[k]);
                    else (apart.Contains(parts[0]) ? apart : unsigned).Add(o[1]);
                    break;
                case Ops.Bitcast when apart.Contains(o[2]):
                    unsigned.Add(o[1]);
                    break;
                case Ops.SRem or Ops.SMod:
                    Fail("no-signed-remainder", $"Forbidden signed remainder `{info.Name}` at word `{at}`");
                    break;
                case Ops.SDiv or Ops.UDiv or Ops.UMod: {
                    var width = widths.GetValueOrDefault(o[0]);
                    var ok = constants.TryGetValue(o[3], out var lanes) && lanes.Length > 0 && lanes.All(l => l != 0 && (info.Code != Ops.SDiv || l != (width == 64 ? ulong.MaxValue : uint.MaxValue))) || (info.Code == Ops.SDiv ? apart : unsigned).Contains(o[3]);
                    if (!ok) {
                        Fail("proved-division", $"`{info.Name}` at word `{at}` lacks proof that divisor `%{o[3]}` excludes `0`{(info.Code == Ops.SDiv ? " and `-1`" : "")}");
                    }
                    break;
                }
                case Ops.ShiftLeftLogical or Ops.ShiftRightLogical or Ops.ShiftRightArithmetic: {
                    if (Math.Min(Mask(o[3]), masked.GetValueOrDefault(o[3], int.MaxValue)) >= widths.GetValueOrDefault(o[0], 32)) {
                        Fail("proved-shift", $"`{info.Name}` at word `{at}` lacks proof that count `%{o[3]}` is in the bit width");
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
                            Fail("no-dynamic-local-array", $"`{info.Name}` at word `{at}` needs a scalar constant index for local type `%{type}`, found `%{index}`");
                            break;
                        }
                        if (insts[decl].Info.Code == Ops.TypeArray) {
                            if (!constants.TryGetValue(aggregate[2], out var length) || length.Length != 1 || value[0] >= length[0]) {
                                Fail("no-dynamic-local-array", $"`{info.Name}` at word `{at}` lacks proof that index `{value[0]}` fits local array `%{type}`");
                            }
                            type = aggregate[1];
                        } else if (value[0] < (ulong)(aggregate.Length - 1)) {
                            type = aggregate[1 + (int)value[0]];
                        } else {
                            Fail("no-dynamic-local-array", $"`{info.Name}` at word `{at}` selects missing member `{value[0]}` of local struct `%{type}`");
                        }
                    }
                    break;
            }
            foreach (var (kind, value) in Ops.Operands(info, o)) {
                if (kind == Word.Id && globals.Contains(value) && !iface.Contains(value)) {
                    Fail("interface-complete", $"`{info.Name}` at word `{at}` references global `%{value}` missing from the entry interface");
                }
            }
        }
    }
}
