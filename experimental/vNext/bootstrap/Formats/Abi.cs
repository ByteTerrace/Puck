using System.Text;

namespace Puck.Formats;

/// <summary>Identifies a calling convention for a function signature.</summary>
/// <remarks>
/// <see cref="C"/> represents the host platform's C convention; images carry both System V and Win64 thunks, and the loader selects the matching one.
/// </remarks>
public enum Convention { Puck, Win64, SysV, C }

/// <summary>Represents a canonical function signature and its domain-separated SHA-256 hash.</summary>
public sealed record Signature(Convention Convention, Seq<Kind> Args, Kind? Result, bool Variadic = false) {
    /// <summary>Gets extra return components (remaining vector lanes, view length, or optional presence flag) in ABI order.</summary>
    public Seq<Kind> More { get; init; } = Seq<Kind>.Empty;

    public static Signature Of(IReadOnlyList<Kind> args, IReadOnlyList<Kind> results) => new(Convention.Puck, args.ToArray(), results.Count > 0 ? results[0] : null) { More = results.Skip(1).ToArray() };

    public static Signature Puck(Kind? result, params Kind[] args) => new(Convention.Puck, args, result);

    public string Text {
        get {
            var sb = new StringBuilder();
            if (Convention != Convention.Puck) {
                sb.Append(Convention switch { Convention.Win64 => "win64 ", Convention.SysV => "sysv ", _ => "c " });
            }
            sb.Append("fn(").Append(string.Join(',', Args.Select(a => a.Name)));
            if (Variadic) {
                sb.Append(Args.Count > 0 ? ",..." : "...");
            }
            sb.Append(")->").Append(Result is { } r ? r.Name : "()");
            foreach (var more in More) {
                sb.Append(',').Append(more.Name);
            }
            return sb.ToString();
        }
    }

    public Digest Hash => Hash_(Text);
    static Digest Hash_(string text) => Formats.Hash.Tagged("puck.sig.v1", Encoding.ASCII.GetBytes(text));

    public override string ToString() => Text;

    /// <summary>Returns this signature specialized to <paramref name="platform"/> if its convention is <see cref="Convention.C"/>.</summary>
    public Signature On(Convention platform) => Convention == Convention.C ? this with { Convention = platform } : this;

    public static Signature Parse(string text) {
        Refusal Bad() => new("ABI02", $"signature '{text}' is not in the signature grammar (fn(types)->type, types i8..u64, bool, float32, ptr); write it as spec/abi.md §4 does");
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
        var args = new List<Kind>();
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
        Kind? r = result == "()" ? null : Type(gives[0]) ?? throw Bad();
        if (gives.Length > 1 && (conv != Convention.Puck || r is null)) {
            throw Bad();
        }
        var sig = new Signature(conv, args.ToArray(), r, variadic) { More = gives.Skip(1).Select(t => Type(t) ?? throw Bad()).ToArray() };
        if (sig.Text != text) {
            throw Bad();
        }
        return sig;
    }

    /// <summary>Returns the scalar <see cref="Kind"/> allowed in signatures, or <see langword="null"/> otherwise.</summary>
    static Kind? Type(string s) => Kinds.Named(s) is { } k && (k.IsInt ? k.Size <= 8 : k is Kind.Bool or Kind.Float32 or Kind.Ptr) ? k : null;
}

/// <summary>Maps calling-convention arguments, results, and gate classes to ABI locations.</summary>
public static class Abi {
    static readonly string[] PuckInts = ["rdi", "rsi", "rdx", "rcx", "r8", "r9"];
    static readonly string[] Win64Ints = ["rcx", "rdx", "r8", "r9"];

    /// <summary>
    /// Returns callee-entry argument locations (register or <c>[rsp+N]</c> with return address at <c>[rsp]</c>) and the result register (<c>-</c> for void).
    /// </summary>
    public static (string[] Args, string Result) Locate(Convention c, IReadOnlyList<Kind> args, Kind? result) {
        if (c == Convention.C) {
            throw new ArgumentException("c names the platform's convention, which has no locations of its own; locate On(platform)");
        }
        var locs = new string[args.Count];
        if (c == Convention.Win64) {
            for (var i = 0; i < args.Count; i++) {
                locs[i] = i < 4
                    ? (args[i] == Kind.Float32 ? $"xmm{i}" : Win64Ints[i])
                    : $"[rsp+{8 + 32 + 8 * (i - 4)}]";
            }
        } else {
            int ints = 0, floats = 0, stack = 0;
            for (var i = 0; i < args.Count; i++) {
                if (args[i] == Kind.Float32 && floats < 8) {
                    locs[i] = $"xmm{floats++}";
                } else if (args[i] != Kind.Float32 && ints < 6) {
                    locs[i] = PuckInts[ints++];
                } else {
                    locs[i] = $"[rsp+{8 + 8 * stack++}]";
                }
            }
        }
        var r = result is null ? "-" : result == Kind.Float32 ? "xmm0" : "rax";
        return (locs, r);
    }

    /// <summary>Returns the <c>al</c> value for a System V variadic call: the count of <c>xmm</c> registers used (capped at 8).</summary>
    public static int VectorRegisters(IReadOnlyList<Kind> args) => Math.Min(8, args.Count(a => a == Kind.Float32));

    /// <summary>Encodes a gate class word: argument count in bits 0–3, return flag in bit 8.</summary>
    public static uint GateClass(int args, bool result) {
        var gate = (uint)args | (result ? 0x100u : 0);
        if (args is < 0 or > 6) {
            throw new Refusal("ABI04", $"Gate class 0x{gate:x} specifies {args} arguments, exceeding the maximum of 6 integer or pointer arguments. Pass arguments through a pointer instead.");
        }
        return gate;
    }
}

/// <summary>Defines the HostTable v1 layout, entries, and interface digest.</summary>
public static class HostTable {
    public const int Version = 1;
    /// <summary>Header size in bytes: <c>hash[32]</c>, <c>u32 version</c>, <c>platform</c>, <c>isa</c>, <c>page</c>, <c>capabilities</c>, and <c>count</c>.</summary>
    public const int HeaderSize = 56;
    /// <summary>Capability flag indicating that <c>map</c> can make code executable at run time.</summary>
    public const uint MapsCode = 1;

    /// <summary>Gets each HostTable entry with its signature and parameter names. Names are excluded from the table and its digest.</summary>
    public static IReadOnlyList<(string Name, string Signature, string Names)> Entries { get; } = [
        ("log", "fn(ptr,u64)->()", "text length"),
        ("now_ns", "fn()->u64", ""),
        ("sym", "fn(ptr,ptr)->ptr", "library symbol"),
        ("object", "fn(ptr,ptr)->ptr", "digest length"),
        ("fetch", "fn(ptr)->u32", "digest"),
        ("store", "fn(ptr,u64,ptr)->u32", "bytes length digest"),
        ("release", "fn(ptr)->()", "object"),
        ("map", "fn(ptr,ptr)->u32", "plan handle"),
        ("unmap", "fn(u64)->()", "handle"),
        ("export", "fn(u64,u32,u32)->ptr", "handle block ordinal"),
        ("reserve", "fn(u32,u64)->ptr", "pool bytes"),
        ("seal", "fn()->()", ""),
        ("commit", "fn(ptr,u64)->u32", "pages bytes"),
        ("decommit", "fn(ptr,u64)->()", "pages bytes"),
        ("thread", "fn(u32,u64,u64)->u32", "ordinal argument stack"),
        ("wait", "fn(ptr,u32,u64)->u32", "word expected timeout"),
        ("wake", "fn(ptr,u32)->()", "word count"),
        ("quiescent", "fn()->()", ""),
        ("gate", "fn(u32,u32,ptr,u64)->ptr", "index class target closed"),
        ("next", "fn(ptr)->()", "plan"),
        ("stage_stub", "fn(ptr)->u32", "stub"),
        ("spawn", "fn(ptr,ptr,u64)->u32", "product arguments length"),
        ("install", "fn(ptr,u64)->u32", "manifest sequence"),
        ("cpu", "fn()->u64", ""),
        ("ready", "fn()->()", ""),
        ("quit", "fn()->ptr", ""),
        ("checkpoint", "fn(ptr,ptr,ptr)->u32", "world from to"),
        ("save", "fn(ptr,ptr,ptr,u64,ptr,ptr)->u32", "checkpoint from snapshot length wanted out"),
        ("saved", "fn(ptr,ptr,ptr)->u32", "digest view length"),
    ];

    public static string Text => string.Concat(Entries.Select((e, i) => $"{i} {e.Name} {e.Signature}\n"));
    public static Digest InterfaceHash => Hash.Tagged("puck.host.v1", Encoding.ASCII.GetBytes(Text));
    public static int Offset(int entry) => HeaderSize + 8 * entry;
    public static int Size => HeaderSize + 8 * Entries.Count;

    /// <summary>Validates that <paramref name="got"/> matches <see cref="InterfaceHash"/> before calling any entry, throwing <c>ABI01</c> otherwise.</summary>
    public static void Check(Digest got) {
        if (got != InterfaceHash) {
            throw new Refusal("ABI01", $"HostTable digest mismatch: found {got}, expected {InterfaceHash}. Restart using a stub and node from the same release.");
        }
    }
}
