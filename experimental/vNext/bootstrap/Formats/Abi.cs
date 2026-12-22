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

    /// <summary>Gets every return component in ABI order.</summary>
    public IReadOnlyList<Kind> Results => Result is { } first ? [first, .. More] : [];

    public static Signature Of(IReadOnlyList<Kind> args, IReadOnlyList<Kind> results) => new(Convention.Puck, args.ToArray(), results.Count > 0 ? results[0] : null) { More = results.Skip(1).ToArray() };

    public static Signature Puck(Kind? result, params Kind[] args) => new(Convention.Puck, args, result);

    public string Text {
        get {
            var sb = new StringBuilder();
            sb.Append(Convention switch { Convention.Puck => "", Convention.Win64 => "win64 ", Convention.SysV => "sysv ", Convention.C => "c " });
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

    /// <summary>Gets the hash that an import and its export must share (spec/abi.md §4).</summary>
    /// <remarks>
    /// A Puck signature also hashes where its values lie and which registers a call preserves, so images from compilers with
    /// different rules refuse each other (<c>PKM23</c>) instead of reading the wrong registers. Platforms own the foreign rules.
    /// </remarks>
    public Digest Hash => Formats.Hash.Tagged("puck.sig.v2", Encoding.ASCII.GetBytes(Convention == Convention.Puck ? $"{Text} = {Abi.Described(this)}" : Text));

    public override string ToString() => Text;

    /// <summary>Returns this signature specialized to <paramref name="platform"/> if its convention is <see cref="Convention.C"/>.</summary>
    public Signature On(Convention platform) => Convention == Convention.C ? this with { Convention = platform } : this;

    public static Signature Parse(string text) {
        Refusal Bad() => new("ABI02", $"Invalid ABI signature `{text}`. Use the canonical form in `spec/abi.md` §4, for example `fn(ptr)->u32`.");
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
/// <remarks>Single table defining the Puck ABI; the back end, signature hashes, and <c>spec/vectors/abi</c> all read it.</remarks>
public static class Abi {
    static readonly string[] PuckInts = ["rdi", "rsi", "rdx", "rcx", "r8", "r9"];
    static readonly string[] PuckResults = ["rax", "rdx", "rcx", "rsi", "rdi", "r8", "r9"];
    static readonly string[] Win64Ints = ["rcx", "rdx", "r8", "r9"];

    /// <summary>Gets the general registers a Puck function preserves.</summary>
    public static IReadOnlyList<string> Preserved { get; } = ["rbx", "rbp", "r12", "r13", "r14", "r15"];

    /// <summary>
    /// The stub's function behind a <see cref="ImportKind.Split"/> slot: context, first step, step after the last, steps in a range, and the function that runs a range.
    /// It returns the first step that left the loop, or the step after the last.
    /// </summary>
    /// <remarks>The function of a range takes its context and steps in the same registers, and its place in that of the steps in a range.</remarks>
    public static Signature Split { get; } = Signature.Parse("fn(ptr,u32,u32,u32,ptr)->u32");

    /// <summary>Returns argument and result locations: a register, or <c>[rsp+N]</c> on callee entry with the return address at <c>[rsp]</c>.</summary>
    /// <remarks>Puck results past the registers use caller-allocated slots above the stack arguments. Foreign conventions return at most one value.</remarks>
    public static (string[] Args, string[] Results) Locate(Convention c, IReadOnlyList<Kind> args, IReadOnlyList<Kind> results) {
        if (c == Convention.C) {
            throw new ArgumentException("Resolve `c` to `win64` or `sysv` with `On(platform)` before locating arguments");
        }
        if (c != Convention.Puck && results.Count > 1) {
            throw new ArgumentException("A foreign convention returns at most one value", nameof(results));
        }
        var stack = 0;
        if (c == Convention.Win64) {
            return ([.. args.Select((a, i) => i >= 4 ? $"[rsp+{8 + 32 + 8 * (i - 4)}]" : a == Kind.Float32 ? $"xmm{i}" : Win64Ints[i])], In(results, PuckResults));
        }
        return (In(args, PuckInts), In(results, PuckResults));

        string[] In(IReadOnlyList<Kind> values, string[] registers) {
            var (ints, floats) = (0, 0);
            return [.. values.Select(v => v == Kind.Float32
                ? floats < 8 ? $"xmm{floats++}" : $"[rsp+{8 + 8 * stack++}]"
                : ints < registers.Length ? registers[ints++] : $"[rsp+{8 + 8 * stack++}]")];
        }
    }

    /// <summary>Returns the rules that <paramref name="s"/> relies on: <c>arguments ; results ; preserved registers</c>, with <c>-</c> for none.</summary>
    public static string Described(Signature s) {
        var (args, results) = Locate(s.Convention, s.Args, s.Results);
        static string Listed(IReadOnlyList<string> places) => places.Count == 0 ? "-" : string.Join(' ', places);
        return $"{Listed(args)} ; {Listed(results)} ; {Listed(Preserved)}";
    }

    /// <summary>Returns the <c>al</c> value for a System V variadic call: the count of <c>xmm</c> registers used (capped at 8).</summary>
    public static int VectorRegisters(IReadOnlyList<Kind> args) => Math.Min(8, args.Count(a => a == Kind.Float32));

    /// <summary>Encodes a gate class word: argument count in bits 0–3, return flag in bit 8.</summary>
    public static uint GateClass(int args, bool result) {
        var gate = (uint)args | (result ? 0x100u : 0);
        if (args is < 0 or > 6) {
            throw new Refusal("ABI04", $"Gate class `0x{gate:x}` has argument count `{args}` outside `0..=6`");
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

    /// <summary>Gets each HostTable entry with its signature and parameter names. Only parameter names are excluded from the table and its digest.</summary>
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
        ("edit", "fn(ptr,ptr)->u32", "view length"),
        ("team", "fn(u32,u64)->u32", "helpers stack"),
        ("attempt", "fn(u64,ptr,ptr,ptr)->u32", "plan target context text"),
        ("each", "fn(u32,ptr,ptr,ptr)->()", "count target host own"),
        ("forget", "fn(ptr)->u32", "identity"),
    ];

    public static string Text => string.Concat(Entries.Select((e, i) => $"{i} {e.Name} {e.Signature}\n"));
    public static Digest InterfaceHash => Hash.Tagged("puck.host.v1", Encoding.ASCII.GetBytes(Text));
    public static int Offset(int entry) => HeaderSize + 8 * entry;
    public static int Size => HeaderSize + 8 * Entries.Count;

    /// <summary>Validates that <paramref name="got"/> matches <see cref="InterfaceHash"/> before calling any entry, throwing <c>ABI01</c> otherwise.</summary>
    public static void Check(Digest got) {
        if (got != InterfaceHash) {
            throw new Refusal("ABI01", $"HostTable digest mismatch: found `{got}`, expected `{InterfaceHash}`. Restart using a stub and node from the same release.");
        }
    }
}
