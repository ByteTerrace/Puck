using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// What a SPIR-V module of target 1 means, read from its words by the SPIR-V 1.6 specification alone: the opcodes are written here as that
/// specification numbers them, and nothing is asked of the back end that wrote them. It says whose a wrong picture is. A module that means
/// what its PIR means and gives something else on a device has found a defect of the device; one that means something else is ours, and
/// needs no device to show it.
///
/// Tools that run SPIR-V on a processor exist (Talvos, which has had no release since 2019; SwiftShader and Mesa's lavapipe, whole Vulkan
/// drivers that compile it). None says which results the specification leaves open, and that is what a device is held to here.
/// </summary>
public sealed class SpirVMeaning {
    /// <summary>The module's own words break a rule that makes a result poison or the behaviour undefined.</summary>
    public sealed class Undefined(string message) : Exception(message);

    readonly record struct Inst(int Op, uint[] W);
    sealed record Shape(PType? Lanes, uint[] Members);

    readonly Dictionary<uint, Shape> types = [];
    readonly Dictionary<uint, (uint Storage, uint Pointee)> pointers = [];
    readonly Dictionary<uint, May[]> constants = [];
    readonly Dictionary<uint, uint> variables = [];
    readonly Dictionary<uint, uint> locations = [], builtins = [];
    readonly Dictionary<(uint Type, uint Member), uint> offsets = [];
    readonly Dictionary<uint, List<Inst>> blocks = [];
    readonly uint first;

    public SpirVMeaning(ReadOnlySpan<byte> blob) {
        var w = MemoryMarshal.Cast<byte, uint>(blob).ToArray();
        List<Inst>? block = null;
        for (var at = 5; at < w.Length; at += (int)(w[at] >> 16)) {
            var i = new Inst((int)(w[at] & 0xFFFF), w[(at + 1)..(at + (int)(w[at] >> 16))]);
            switch (i.Op) {
                case 20: types[i.W[0]] = new(PType.Bool, []); break;                                        // OpTypeBool
                case 21: types[i.W[0]] = new(i.W[2] == 1 ? PType.I32 : PType.U32, []); break;               // OpTypeInt
                case 22: types[i.W[0]] = new(PType.Float32, []); break;                                         // OpTypeFloat
                case 23: types[i.W[0]] = new(types[i.W[1]].Lanes! with { Lanes = (int)i.W[2] }, []); break; // OpTypeVector
                case 30: types[i.W[0]] = new(null, i.W[1..]); break;                                        // OpTypeStruct
                case 32: pointers[i.W[0]] = (i.W[1], i.W[2]); break;                                        // OpTypePointer
                case 41 or 42: constants[i.W[1]] = [May.Of(i.Op == 41 ? 1 : 0)]; break;                     // OpConstantTrue, OpConstantFalse
                case 43: constants[i.W[1]] = [May.FromBits(types[i.W[0]].Lanes!, i.W[2])]; break;           // OpConstant
                case 44: constants[i.W[1]] = [.. i.W[2..].SelectMany(p => constants[p])]; break;            // OpConstantComposite
                case 59: variables[i.W[1]] = i.W[0]; break;                                                 // OpVariable
                case 71 when i.W[1] == 30: locations[i.W[0]] = i.W[2]; break;                               // OpDecorate Location
                case 71 when i.W[1] == 11: builtins[i.W[0]] = i.W[2]; break;                                // OpDecorate BuiltIn
                case 72 when i.W[2] == 35: offsets[(i.W[0], i.W[1])] = i.W[3]; break;                       // OpMemberDecorate Offset
                case 248:                                                                                   // OpLabel
                    if (first == 0) {
                        first = i.W[0];
                    }
                    blocks[i.W[0]] = block = [];
                    break;
                case 56: block = null; break;                                                               // OpFunctionEnd
                default: block?.Add(i); break;
            }
        }
    }

    /// <summary>What the entry's inputs are, by <c>Location</c> or by <c>BuiltIn</c>'s number, and its push block's bytes.</summary>
    public sealed record Given(Dictionary<uint, May[]> Locations, Dictionary<uint, May[]> BuiltIns, byte[] Push);

    /// <summary>The value each output location ends with, the position at 2^32 - 1; null when too many conditions were open to follow them all.</summary>
    public Dictionary<uint, May[]>? Run(Given given) {
        // Where a condition is open both ways are run to the end, and past so many of them it is given up.
        const int Most = 16;
        Dictionary<uint, May[]>? merged = null;
        var paths = 1;
        var visited = 0;
        void Path(uint label, uint from, Dictionary<uint, May[]> values, Dictionary<uint, (uint Type, int Offset)> places, Dictionary<uint, May[]> outputs) {
            while (true) {
                if (++visited > 1_000_000) {
                    throw new Undefined("a million blocks run, and no end: a loop has lost its bound");
                }
                var arriving = new List<(uint, May[])>();
                foreach (var i in blocks[label]) {
                    May[] V(uint id) => constants.TryGetValue(id, out var c) ? c : values[id];
                    if (i.Op == 245) {  // OpPhi: all of a block's at once
                        var k = Array.IndexOf(i.W, from, 2);
                        while (k >= 0 && (k & 1) == 0) {
                            k = Array.IndexOf(i.W, from, k + 1);  // a value's id, not a block's
                        }
                        arriving.Add((i.W[1], V(i.W[k - 1])));
                        continue;
                    }
                    foreach (var (id, v) in arriving) {
                        values[id] = v;
                    }
                    arriving.Clear();
                    switch (i.Op) {
                        case 246 or 247: continue;  // OpLoopMerge, OpSelectionMerge
                        case 249:                   // OpBranch
                            (from, label) = (label, i.W[0]);
                            goto next;
                        case 250: {                 // OpBranchConditional
                            var way = V(i.W[0])[0];
                            if (!way.Known) {
                                if (++paths <= Most) {
                                    Path(i.W[1], label, new(values), new(places), new(outputs));
                                }
                                if (paths > Most) {
                                    return;
                                }
                            }
                            (from, label) = (label, way.Known && !way.Whole.IsZero ? i.W[1] : i.W[2]);
                            goto next;
                        }
                        case 253:                   // OpReturn
                            merged = merged is null ? outputs : merged.ToDictionary(p => p.Key, p => p.Value.Zip(outputs[p.Key], (a, b) => a.Or(b)).ToArray());
                            return;
                        case 62:                    // OpStore
                            outputs[locations.TryGetValue(i.W[0], out var at) ? at : uint.MaxValue] = V(i.W[1]);
                            continue;
                        case 65:                    // OpAccessChain, into the push block
                            var block = pointers[variables[i.W[2]]].Pointee;
                            var member = (uint)V(i.W[3])[0].Whole;
                            places[i.W[1]] = (types[block].Members[member], (int)offsets[(block, member)]);
                            continue;
                        case 61: {                  // OpLoad
                            values[i.W[1]] = places.TryGetValue(i.W[2], out var place)
                                ? [.. Enumerable.Range(0, types[place.Type].Lanes!.Lanes).Select(k => May.FromBits(types[place.Type].Lanes!, BitConverter.ToUInt32(given.Push, place.Offset + (4 * k))))]
                                : locations.TryGetValue(i.W[2], out var l) ? given.Locations[l] : given.BuiltIns[builtins[i.W[2]]];
                            continue;
                        }
                    }
                    values[i.W[1]] = Value(i, types[i.W[0]].Lanes!, V);
                }
                throw new Undefined($"block %{label} has no end");
                next:;
            }
        }
        Path(first, 0, [], [], []);
        return paths <= Most ? merged : null;
    }

    static May[] Value(Inst i, PType t, Func<uint, May[]> v) {
        May[] a = i.Op == 12 ? v(i.W[4]) : v(i.W[2]);  // an extended instruction names its set and itself first
        May[] b = i.W.Length > 3 && i.Op is not (81 or 12) ? v(i.W[3]) : [];
        May[] Lanes(Func<int, May> f) => [.. Enumerable.Range(0, t.Lanes).Select(f)];
        // A whole result is its low 32 bits, read by its own type; a result nothing is promised of stays so.
        May Bits(int k, Func<uint, uint> f) => a[k] is { Known: true } x ? May.Of(Puck.Pir.Literals.Value(t.Element, f(Low(x)))) : May.Nothing;
        May Both(int k, Func<uint, uint, uint> f) => a[k] is { Known: true } x && b[k] is { Known: true } y ? May.Of(Puck.Pir.Literals.Value(t.Element, f(Low(x), Low(y)))) : May.Nothing;
        May Test(int k, Func<uint, uint, bool> f) => a[k] is { Known: true } x && b[k] is { Known: true } y ? May.Of(f(Low(x), Low(y)) ? 1 : 0) : May.Nothing;
        static uint Low(May m) => (uint)(m.Whole & uint.MaxValue);
        static uint Count(uint n) => n < 32 ? n : throw new Undefined($"a shift by {n}: poison at the width and over");
        static uint By(uint n) => n != 0 ? n : throw new Undefined("a division by zero");
        static int Signed(uint x, uint n) => n != 0 && !(x == 0x80000000 && n == uint.MaxValue) ? (int)n : throw new Undefined($"{(int)x} over {(int)n}");
        switch (i.Op) {
            case 80: return [.. i.W[2..].SelectMany(v)];                                  // OpCompositeConstruct
            case 81: return [a[i.W[3]]];                                                  // OpCompositeExtract
            case 82: {                                                                    // OpCompositeInsert: the part, then the whole
                var whole = (May[])b.Clone();
                whole[i.W[4]] = a[0];
                return whole;
            }
            case 111: return Lanes(k => a[k].Known ? May.Real32((int)Low(a[k])) : May.Nothing);   // OpConvertSToF
            case 112: return Lanes(k => a[k].Known ? May.Real32(Low(a[k])) : May.Nothing);        // OpConvertUToF
            case 124: return Lanes(k => Bits(k, x => x));                                 // OpBitcast, between whole numbers
            case 126: return Lanes(k => Bits(k, x => 0 - x));                             // OpSNegate
            case 127: return Lanes(k => -a[k]);                                           // OpFNegate
            case 128: return Lanes(k => Both(k, (x, y) => x + y));                        // OpIAdd
            case 129: return Lanes(k => a[k] + b[k]);                                     // OpFAdd
            case 130: return Lanes(k => Both(k, (x, y) => x - y));                        // OpISub
            case 131: return Lanes(k => a[k] - b[k]);                                     // OpFSub
            case 132: return Lanes(k => Both(k, (x, y) => x * y));                        // OpIMul
            case 133: return Lanes(k => a[k] * b[k]);                                     // OpFMul
            case 134: return Lanes(k => Both(k, (x, y) => x / By(y)));                    // OpUDiv
            case 135: return Lanes(k => Both(k, (x, y) => (uint)((int)x / Signed(x, y)))); // OpSDiv, toward zero
            case 136: return Lanes(k => a[k] / b[k]);                                     // OpFDiv
            case 137: return Lanes(k => Both(k, (x, y) => x % By(y)));                    // OpUMod
            case 164: return Lanes(k => Test(k, (x, y) => x == y));                       // OpLogicalEqual
            case 165: return Lanes(k => Test(k, (x, y) => x != y));                       // OpLogicalNotEqual
            case 166: return Lanes(k => May.Any(a[k], b[k]));                             // OpLogicalOr
            case 167: return Lanes(k => May.Both(a[k], b[k]));                            // OpLogicalAnd
            case 168: return Lanes(k => Bits(k, x => x ^ 1));                             // OpLogicalNot
            case 169: {                                                                   // OpSelect: one bool for all lanes, or one each
                var c = v(i.W[4]);
                return Lanes(k => a[a.Length == 1 ? 0 : k] is { Known: true } way ? way.Whole.IsZero ? c[k] : b[k] : b[k].Or(c[k]));
            }
            case 170: return Lanes(k => Test(k, (x, y) => x == y));                       // OpIEqual
            case 171: return Lanes(k => Test(k, (x, y) => x != y));                       // OpINotEqual
            case 172: return Lanes(k => Test(k, (x, y) => x > y));                        // OpUGreaterThan
            case 173: return Lanes(k => Test(k, (x, y) => (int)x > (int)y));              // OpSGreaterThan
            case 174: return Lanes(k => Test(k, (x, y) => x >= y));                       // OpUGreaterThanEqual
            case 175: return Lanes(k => Test(k, (x, y) => (int)x >= (int)y));             // OpSGreaterThanEqual
            case 176: return Lanes(k => Test(k, (x, y) => x < y));                        // OpULessThan
            case 177: return Lanes(k => Test(k, (x, y) => (int)x < (int)y));              // OpSLessThan
            case 178: return Lanes(k => Test(k, (x, y) => x <= y));                       // OpULessThanEqual
            case 179: return Lanes(k => Test(k, (x, y) => (int)x <= (int)y));             // OpSLessThanEqual
            case 180: return Lanes(k => May.Compare(Cmp.Eq, a[k], b[k]));                 // OpFOrdEqual
            case 183: return Lanes(k => May.Compare(Cmp.Ne, a[k], b[k]));                 // OpFUnordNotEqual
            case 184: return Lanes(k => May.Compare(Cmp.Lt, a[k], b[k]));                 // OpFOrdLessThan
            case 186: return Lanes(k => May.Compare(Cmp.Gt, a[k], b[k]));                 // OpFOrdGreaterThan
            case 188: return Lanes(k => May.Compare(Cmp.Le, a[k], b[k]));                 // OpFOrdLessThanEqual
            case 190: return Lanes(k => May.Compare(Cmp.Ge, a[k], b[k]));                 // OpFOrdGreaterThanEqual
            case 194: return Lanes(k => Both(k, (x, n) => x >> (int)Count(n)));           // OpShiftRightLogical
            case 195: return Lanes(k => Both(k, (x, n) => (uint)((int)x >> (int)Count(n)))); // OpShiftRightArithmetic
            case 196: return Lanes(k => Both(k, (x, n) => x << (int)Count(n)));           // OpShiftLeftLogical
            case 197: return Lanes(k => Both(k, (x, y) => x | y));                        // OpBitwiseOr
            case 198: return Lanes(k => Both(k, (x, y) => x ^ y));                        // OpBitwiseXor
            case 199: return Lanes(k => Both(k, (x, y) => x & y));                        // OpBitwiseAnd
            case 200: return Lanes(k => Bits(k, x => ~x));                                // OpNot
            case 205: return Lanes(k => Bits(k, x => (uint)BitOperations.PopCount(x)));   // OpBitCount
            case 12: {                                                                    // OpExtInst, GLSL.std.450
                b = i.W.Length > 5 ? v(i.W[5]) : [];
                return i.W[3] switch {
                    4 => Lanes(k => May.Magnitude(a[k])),                                 // FAbs
                    5 => Lanes(k => Bits(k, x => (uint)((int)x < 0 ? 0 - x : x))),        // SAbs
                    37 => Lanes(k => May.Least(a[k], b[k])),                              // FMin
                    38 => Lanes(k => Both(k, Math.Min)),                                  // UMin
                    39 => Lanes(k => Both(k, (x, y) => (uint)Math.Min((int)x, (int)y))),  // SMin
                    40 => Lanes(k => May.Greatest(a[k], b[k])),                           // FMax
                    41 => Lanes(k => Both(k, Math.Max)),                                  // UMax
                    42 => Lanes(k => Both(k, (x, y) => (uint)Math.Max((int)x, (int)y))),  // SMax
                    73 => Lanes(k => Bits(k, x => x == 0 ? uint.MaxValue : (uint)BitOperations.TrailingZeroCount(x))),    // FindILsb
                    75 => Lanes(k => Bits(k, x => x == 0 ? uint.MaxValue : 31 - (uint)BitOperations.LeadingZeroCount(x))), // FindUMsb
                    _ => throw new NotSupportedException($"GLSL.std.450 instruction {i.W[3]}; give it its meaning here"),
                };
            }
            default: throw new NotSupportedException($"opcode {i.Op}; give it its meaning here");
        }
    }

    /// <summary>
    /// The module with every float32 +, -, ×, / and negation decorated NoContraction (42), so each keeps the precision Vulkan promises of it alone.
    /// Undecorated, as target 1 writes them, a device "may rearrange floating-point operations using any of the mathematical properties
    /// governing the expressions in precise arithmetic", and then no reference bounds an expression of several.
    /// </summary>
    public static byte[] Precise(ReadOnlySpan<byte> blob) {
        var w = MemoryMarshal.Cast<byte, uint>(blob).ToArray();
        var decorations = new List<uint>();
        var globals = 0;
        for (var at = 5; at < w.Length; at += (int)(w[at] >> 16)) {
            var op = w[at] & 0xFFFF;
            if (globals == 0 && op is >= 19 and <= 33) {
                globals = at;  // the first type: annotations end here (SPIR-V 1.6 §2.4)
            }
            if (op is 127 or 129 or 131 or 133 or 136) {
                decorations.AddRange([(3u << 16) | 71, w[at + 2], 42]);
            }
        }
        uint[] made = [.. w[..globals], .. decorations, .. w[globals..]];
        return MemoryMarshal.AsBytes(made.AsSpan()).ToArray();
    }
}
