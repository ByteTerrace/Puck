using System.Text;

namespace Puck.Formats;

/// <summary>The types a signature can hold (spec/abi.md §4).</summary>
public enum AbiType { I8, I16, I32, I64, U8, U16, U32, U64, Bool, F32, Ptr }

/// <summary>The conventions a call can take (spec/abi.md §2). <see cref="C"/> is the platform's C convention: an image holds
/// a System V and a Win64 thunk for each such signature and the map selects the platform's (spec/image.md §2, kind 3).</summary>
public enum Convention { Puck, Win64, SysV, C }

/// <summary>A function signature in spec/abi.md §4's text form, with its hash.</summary>
public sealed record Signature(Convention Convention, Seq<AbiType> Args, AbiType? Result, bool Variadic = false) {
    /// <summary>What a Puck function gives beside its result, in the second register: a view's length, or whether there is a number at all (spec/abi.md §1).</summary>
    public AbiType? Second { get; init; }

    /// <summary>A Puck function by all it gives: nothing, one value or two.</summary>
    public static Signature Of(IReadOnlyList<AbiType> args, IReadOnlyList<AbiType> results) => new(Convention.Puck, args.ToArray(), results.Count > 0 ? results[0] : null) { Second = results.Count > 1 ? results[1] : null };

    public static Signature Puck(AbiType? result, params AbiType[] args) => new(Convention.Puck, args, result);

    public static string Name(AbiType t) => t.ToString().ToLowerInvariant();

    public string Text {
        get {
            var sb = new StringBuilder();
            if (Convention != Convention.Puck) {
                sb.Append(Convention switch { Convention.Win64 => "win64 ", Convention.SysV => "sysv ", _ => "c " });
            }
            sb.Append("fn(").Append(string.Join(',', Args.Select(Name)));
            if (Variadic) {
                sb.Append(Args.Count > 0 ? ",..." : "...");
            }
            sb.Append(")->").Append(Result is { } r ? Name(r) : "()");
            if (Second is { } more) {
                sb.Append(',').Append(Name(more));
            }
            return sb.ToString();
        }
    }

    public Digest Hash => Hash_(Text);
    static Digest Hash_(string text) => Formats.Hash.Tagged("puck.sig.v1", Encoding.ASCII.GetBytes(text));

    public override string ToString() => Text;

    /// <summary>A <c>c</c> signature on a platform: the same signature in that platform's convention.</summary>
    public Signature On(Convention platform) => Convention == Convention.C ? this with { Convention = platform } : this;

    public static Signature Parse(string text) {
        Refusal Bad() => new("ABI02", $"signature '{text}' is not in the signature grammar (fn(types)->type, types i8..u64, bool, f32, ptr); write it as spec/abi.md §4 does");
        var conv = Convention.Puck;
        var rest = text;
        if (rest.StartsWith("win64 ", StringComparison.Ordinal)) {
            conv = Convention.Win64;
            rest = rest[6..];
        } else if (rest.StartsWith("sysv ", StringComparison.Ordinal)) {
            conv = Convention.SysV;
            rest = rest[5..];
        } else if (rest.StartsWith("c ", StringComparison.Ordinal)) {
            conv = Convention.C;
            rest = rest[2..];
        }
        if (!rest.StartsWith("fn(", StringComparison.Ordinal)) {
            throw Bad();
        }
        var close = rest.IndexOf(")->", StringComparison.Ordinal);
        if (close < 0) {
            throw Bad();
        }
        var inner = rest[3..close];
        var result = rest[(close + 3)..];
        var args = new List<AbiType>();
        var variadic = false;
        if (inner.Length > 0) {
            var parts = inner.Split(',');
            for (var i = 0; i < parts.Length; i++) {
                if (parts[i] == "..." && i == parts.Length - 1 && conv != Convention.Puck) {
                    variadic = true;
                    continue;
                }
                args.Add(Type(parts[i]) ?? throw Bad());
            }
        }
        var gives = result.Split(',');
        AbiType? r = result == "()" ? null : Type(gives[0]) ?? throw Bad();
        if (gives.Length > 2 || gives.Length == 2 && conv != Convention.Puck) {
            throw Bad();
        }
        var sig = new Signature(conv, args.ToArray(), r, variadic) { Second = gives.Length == 2 ? Type(gives[1]) ?? throw Bad() : null };
        if (sig.Text != text) {
            throw Bad();
        }
        return sig;
    }

    static AbiType? Type(string s) => s switch {
        "i8" => AbiType.I8, "i16" => AbiType.I16, "i32" => AbiType.I32, "i64" => AbiType.I64,
        "u8" => AbiType.U8, "u16" => AbiType.U16, "u32" => AbiType.U32, "u64" => AbiType.U64,
        "bool" => AbiType.Bool, "f32" => AbiType.F32, "ptr" => AbiType.Ptr,
        _ => null,
    };
}

/// <summary>Where each argument and the result live, for each convention (spec/abi.md §1, §2).</summary>
public static class Abi {
    static readonly string[] PuckInts = ["rdi", "rsi", "rdx", "rcx", "r8", "r9"];
    static readonly string[] Win64Ints = ["rcx", "rdx", "r8", "r9"];

    /// <summary>
    /// The locations of the arguments on entry to the callee (a register, or <c>[rsp+N]</c> with the return address
    /// at <c>[rsp]</c>), and the result's register (<c>-</c> for none).
    /// </summary>
    public static (string[] Args, string Result) Locate(Convention c, IReadOnlyList<AbiType> args, AbiType? result) {
        if (c == Convention.C) {
            throw new ArgumentException("c names the platform's convention, which has no locations of its own; locate On(platform)");
        }
        var locs = new string[args.Count];
        if (c == Convention.Win64) {
            for (var i = 0; i < args.Count; i++) {
                locs[i] = i < 4
                    ? (args[i] == AbiType.F32 ? $"xmm{i}" : Win64Ints[i])
                    : $"[rsp+{8 + 32 + 8 * (i - 4)}]";
            }
        } else {
            int ints = 0, floats = 0, stack = 0;
            for (var i = 0; i < args.Count; i++) {
                if (args[i] == AbiType.F32 && floats < 8) {
                    locs[i] = $"xmm{floats++}";
                } else if (args[i] != AbiType.F32 && ints < 6) {
                    locs[i] = PuckInts[ints++];
                } else {
                    locs[i] = $"[rsp+{8 + 8 * stack++}]";
                }
            }
        }
        var r = result is null ? "-" : result == AbiType.F32 ? "xmm0" : "rax";
        return (locs, r);
    }

    /// <summary>The value a System V variadic call puts in <c>al</c>: the number of xmm registers used.</summary>
    public static int VectorRegisters(IReadOnlyList<AbiType> args) => Math.Min(8, args.Count(a => a == AbiType.F32));

    /// <summary>A gate class (spec/abi.md §6): bits 0-3 the argument count, bit 8 a result.</summary>
    public static uint GateClass(int args, bool result) {
        var gate = (uint)args | (result ? 0x100u : 0);
        if (args is < 0 or > 6) {
            throw new Refusal("ABI04", $"gate class 0x{gate:x} has {args} arguments but gates take at most 6 integers or pointers; pack the arguments behind a pointer");
        }
        return gate;
    }
}

/// <summary>The HostTable v1 (spec/abi.md §5).</summary>
public static class HostTable {
    public const int Version = 1;
    /// <summary>hash[32], u32 version, u32 platform, u32 isa, u32 page, u32 capabilities, u32 count.</summary>
    public const int HeaderSize = 56;
    /// <summary>Capability bit 0: map can make code executable at run time (spec/abi.md §5).</summary>
    public const uint MapsCode = 1;

    public static IReadOnlyList<(string Name, string Signature)> Entries { get; } = [
        ("log", "fn(ptr,u64)->()"),
        ("now_ns", "fn()->u64"),
        ("sym", "fn(ptr,ptr)->ptr"),
        ("object", "fn(ptr,ptr)->ptr"),
        ("fetch", "fn(ptr)->u32"),
        ("store", "fn(ptr,u64,ptr)->u32"),
        ("release", "fn(ptr)->()"),
        ("map", "fn(ptr,ptr)->u32"),
        ("unmap", "fn(u64)->()"),
        ("export", "fn(u64,u32,u32)->ptr"),
        ("reserve", "fn(u32,u64)->ptr"),
        ("seal", "fn()->()"),
        ("commit", "fn(ptr,u64)->u32"),
        ("decommit", "fn(ptr,u64)->()"),
        ("thread", "fn(u32,u64,u64)->u32"),
        ("wait", "fn(ptr,u32,u64)->u32"),
        ("wake", "fn(ptr,u32)->()"),
        ("quiescent", "fn()->()"),
        ("gate", "fn(u32,u32,ptr,u64)->ptr"),
        ("handle_put", "fn(u32,u64)->u32"),
        ("handle_get", "fn(u32)->u64"),
        ("handle_drop", "fn(u32)->()"),
        ("next", "fn(ptr)->()"),
        ("stage_stub", "fn(ptr)->u32"),
        ("spawn", "fn(ptr,ptr,u64)->u32"),
        ("install", "fn(ptr,u64)->u32"),
        ("cpu", "fn()->u64"),
        ("ready", "fn()->()"),
        ("quit", "fn()->ptr"),
        ("checkpoint", "fn(ptr,ptr,ptr)->u32"),
    ];

    public static string Text => string.Concat(Entries.Select((e, i) => $"{i} {e.Name} {e.Signature}\n"));
    public static Digest InterfaceHash => Hash.Tagged("puck.host.v1", Encoding.ASCII.GetBytes(Text));
    public static int Offset(int entry) => HeaderSize + 8 * entry;
    public static int Size => HeaderSize + 8 * Entries.Count;

    /// <summary>The node's check before it touches any entry (ABI01).</summary>
    public static void Check(Digest got) {
        if (got != InterfaceHash) {
            throw new Refusal("ABI01", $"the HostTable's hash is {got} but this node was compiled against {InterfaceHash}; the stub and node disagree on the ABI, so restart into a stub of the same release");
        }
    }
}
