using System.Collections.Immutable;
using System.Diagnostics;

namespace Puck.Compiler.X64;

/// <summary>Symbolic value representing <c>Of + By</c> relative to an unknown base ID, or an immediate constant when <see cref="Of"/> is <see cref="Number"/>.</summary>
public readonly record struct Past(long Of, long By) {
    public const long Number = 0;
    public bool IsNumber => Of == Number;
    public static implicit operator Past(long number) => new(Number, number);
}

/// <summary>Pending flag comparison operands and operand width for resolving conditional jumps.</summary>
public readonly record struct Compared(Past Left, Past Right, bool Wide) {
    /// <summary>Evaluates the conditional jump condition code in <paramref name="opcode"/>, or returns <see langword="null"/> if indeterminate.</summary>
    public bool? Holds(int opcode) {
        if (Left.Of != Right.Of) {
            return null;
        }
        var order = Left.IsNumber && !Wide ? ((int)Left.By).CompareTo((int)Right.By) : Left.By.CompareTo(Right.By);
        var below = Left.IsNumber ? Wide ? ((ulong)Left.By).CompareTo((ulong)Right.By) : ((uint)Left.By).CompareTo((uint)Right.By) : order;
        bool? holds = (Cc)(opcode & 14) switch {
            Cc.Below => below < 0, Cc.Equal => order == 0, Cc.BelowEqual => below <= 0, Cc.Less => order < 0, Cc.LessEqual => order <= 0,
            Cc.Overflow or Cc.Sign or Cc.Parity => null,
            // The low bit is masked off above: an odd condition is the even one before it, negated.
            Cc.NoOverflow or Cc.AboveEqual or Cc.NotEqual or Cc.Above or Cc.NoSign or Cc.NoParity or Cc.GreaterEqual or Cc.Greater
                => throw new UnreachableException($"`{(Cc)(opcode & 14)}` is odd"),
        };
        return holds ^ (opcode & 1) != 0;
    }
}

/// <summary>
/// Tracks symbolic registers, stack words and comparisons for the time estimate. Uses caller constants
/// to distinguish addresses and estimate loop counts.
/// </summary>
public sealed class Known {
    const int Rsp = (int)Gpr.Rsp;
    const long Words = 1L << 40;
    /// <summary>The ID of what rsp is when a function begins.</summary>
    public const long Stack = 1 + Rsp;
    readonly Past[] registers;
    ImmutableDictionary<long, Past> words;
    /// <summary>The most that an unknown value can be, as the comparisons on the way here have it, by its ID.</summary>
    ImmutableDictionary<long, long> limits;
    /// <summary>The values whose limits changed, the last first. Two states share what both had when their ways parted, so that they are joined by what changed since and not by all limits.</summary>
    sealed class Changed(long of, Changed? before) {
        public long Of => of;
        public Changed? Before => before;
        public int Depth { get; } = (before?.Depth ?? 0) + 1;
    }
    Changed? changes;
    /// <summary>Shared fresh-ID counter across forked states so merged paths never collide on symbolic identities.</summary>
    readonly long[] names;
    public Compared? Flags { get; private set; }

    public Known() => (registers, words, limits, names) = ([.. Enumerable.Range(1, 16).Select(r => new Past(r, 0))], ImmutableDictionary<long, Past>.Empty, ImmutableDictionary<long, long>.Empty, [17]);
    /// <summary>What a function knows when it is called with <paramref name="arguments"/> (<see cref="Arguments"/>) and nothing else is known of its caller.</summary>
    public Known((Past, Past, Past, Past, Past, Past) arguments) : this() {
        var (a, b, c, d, e, f) = arguments;
        foreach (var (r, p) in (ReadOnlySpan<(Gpr, Past)>)[(Gpr.Rdi, a), (Gpr.Rsi, b), (Gpr.Rdx, c), (Gpr.Rcx, d), (Gpr.R8, e), (Gpr.R9, f)]) {
            if (p.IsNumber) registers[(int)r] = p;
            else if (p.Of == -2) limits = limits.SetItem(registers[(int)r].Of, p.By);
        }
    }
    Known(Known o) => (registers, words, limits, changes, names, Flags) = ([.. o.registers], o.words, o.limits, o.changes, o.names, o.Flags);
    public Known Copy() => new(this);
    public Past this[int register] => registers[register];
    Past Nobody() => new(names[0]++, 0);

    /// <summary>Joins this state with <paramref name="o"/>, replacing disagreeing registers, stack words, and flags with unknown values.</summary>
    public void Meet(Known o) {
        for (var r = 0; r < 16; r++) {
            registers[r] = registers[r] == o.registers[r] ? registers[r] : Nobody();
        }
        if (words != o.words) {
            words = words.RemoveRange(words.Where(w => !o.words.TryGetValue(w.Key, out var other) || other != w.Value).Select(w => w.Key).ToList());
        }
        if (limits != o.limits) {
            var since = new HashSet<long>();
            for (var (a, b) = (changes, o.changes); a != b;) {
                if ((a?.Depth ?? 0) >= (b?.Depth ?? 0)) (_, a) = (since.Add(a!.Of), a.Before);
                else (_, b) = (since.Add(b!.Of), b.Before);
            }
            foreach (var of in since) {
                var (own, other) = (Limit(of), o.Limit(of));
                if (own is not null && !(other <= own)) Limited(of, other);
            }
        }
        Flags = Flags == o.Flags ? Flags : null;
    }

    /// <summary>The most that the value <paramref name="of"/> can be, or <see langword="null"/> if no comparison on the way here says.</summary>
    public long? Limit(long of) => limits.TryGetValue(of, out var most) ? most : null;

    void Limited(long of, long? most) => (limits, changes) = (most is { } limit ? limits.SetItem(of, limit) : limits.Remove(of), new(of, changes));

    /// <summary>Takes from the pending comparison what the conditional jump <paramref name="opcode"/> says of an unknown value, taken or not.</summary>
    public void Learn(int opcode, bool taken) {
        if (Flags is not { } f || f.Left.IsNumber == f.Right.IsNumber) return;
        var (holds, number, value) = (taken ^ (opcode & 1) != 0, f.Left.IsNumber ? f.Left.By : f.Right.By, f.Left.IsNumber ? f.Right : f.Left);
        long? most = ((Cc)(opcode & 14), holds, f.Left.IsNumber) switch {
            (Cc.Equal, true, _) or (Cc.BelowEqual, true, false) or (Cc.Below, false, true) => number,
            (Cc.Below, true, false) or (Cc.BelowEqual, false, true) => number - 1,
            _ => null,
        };
        if (most - value.By is >= 0 and var limit && !(Limit(value.Of) <= limit)) Limited(value.Of, limit);
    }

    /// <summary>Applies the caller-visible clobbers and return-address pop of an opaque function call.</summary>
    public void Return() {
        Forget();
        registers[Rsp] = registers[Rsp] with { By = registers[Rsp].By + 8 };
    }

    /// <summary>
    /// Forgets what a call leaves in the registers that it may change, and the flags. A walked callee leaves there what its usual way gives, and that way is
    /// the one that most of its calls take: a caller's own jump on the result goes by the caller's share instead, as it does after a call that is not walked.
    /// </summary>
    public void Forget() {
        foreach (var r in (ReadOnlySpan<Gpr>)[Gpr.Rax, Gpr.Rcx, Gpr.Rdx, Gpr.Rsi, Gpr.Rdi, Gpr.R8, Gpr.R9, Gpr.R10, Gpr.R11]) {
            registers[(int)r] = Nobody();
        }
        Flags = null;
    }

    /// <summary>Returns the six integer argument registers (<c>rdi</c>, <c>rsi</c>, <c>rdx</c>, <c>rcx</c>, <c>r8</c>, <c>r9</c>) as known constants, limits or unknown markers.</summary>
    public (Past, Past, Past, Past, Past, Past) Arguments {
        get {
            Past Of(Gpr r) => registers[(int)r] is { IsNumber: true } n ? n : Limit(registers[(int)r].Of) is { } most ? new(-2, registers[(int)r].By + most) : new(-1, 0);
            return (Of(Gpr.Rdi), Of(Gpr.Rsi), Of(Gpr.Rdx), Of(Gpr.Rcx), Of(Gpr.R8), Of(Gpr.R9));
        }
    }

    /// <summary>
    /// Assigns fresh IDs to differing registers and stack words tracked in both states. Clears flags,
    /// returning each new ID with its cell key and value just before replacement.
    /// </summary>
    public Dictionary<long, (long Cell, Past First)> Loosen(Known start) {
        var changed = new Dictionary<long, (long, Past)>();
        Past New(long cell, Past had) {
            var name = Nobody();
            changed.Add(name.Of, (cell, had));
            return name;
        }
        for (var r = 0; r < 16; r++) {
            if (registers[r] != start.registers[r]) {
                registers[r] = New(r, registers[r]);
            }
        }
        foreach (var (at, value) in words) {
            if (start.words.TryGetValue(at, out var had) && had != value) {
                words = words.SetItem(at, New(Words + at, value));
            }
        }
        Flags = null;
        return changed;
    }

    /// <summary>Returns the current symbolic value for a cell key returned by <see cref="Loosen"/>, or <see langword="null"/> if absent.</summary>
    public Past? Cell(long cell) => cell < 16 ? registers[cell] : words.TryGetValue(cell - Words, out var v) ? v : null;

    /// <summary>Returns the symbolic base ID, packed unknown index/scale key, and constant displacement of <paramref name="i"/>'s memory operand.</summary>
    public (long Of, long Index, long At) Address(in Instruction i) {
        var from = i.Base < 0 ? new(-1, 0) : registers[i.Base];
        var by = i.Index < 0 ? 0 : registers[i.Index];
        return (from.Of, by.IsNumber ? -1 : by.Of << 4 | (uint)i.Scale, from.By + i.Disp + by.By * i.Scale);
    }

    /// <summary>Updates registers, stack words, and flags for instruction <paramref name="i"/> using its read/write mask <paramref name="uses"/>.</summary>
    public void Run(Instruction i, Uses uses) {
        var (wide, map, opcode) = (i.Wide, i.Map, i.Opcode);
        var general = !uses.HasFlag(Uses.RmVector);
        var at = i.Memory && Address(i) is { Of: Stack, Index: -1, At: var a } ? a : (long?)null;
        Past Cut(Past v) => !wide && v.IsNumber ? (uint)v.By : v;
        Past Source() => !i.Memory ? general ? registers[i.Rm] : Nobody() : at is { } w && i.Size >= 4 && words.TryGetValue(w, out var v) ? v : Nobody();
        Past Sum(Past x, Past y) => y.IsNumber ? Cut(new(x.Of, x.By + y.By)) : x.IsNumber ? Cut(new(y.Of, x.By + y.By)) : Nobody();
        Past Less(Past x, Past y) => y.IsNumber ? Cut(new(x.Of, x.By - y.By)) : x.Of == y.Of ? Cut(x.By - y.By) : Nobody();
        void Put(Past v) {
            if (!i.Memory) {
                registers[i.Rm] = v;
            } else if (at is { } w) {
                words = i.Size is 4 or 8 ? words.SetItem(w, v) : words.RemoveRange(Enumerable.Range(0, (i.Size + 7) / 8).Select(k => (w & -8) + 8 * k));
            }
        }
        if (map == 0 && opcode is >= 0x50 and < 0x60 or 0xE8 or 0xC3 || map == 0 && opcode == 0xFF && i.Extension == 2) {
            var (push, top) = (opcode is < 0x58 or 0xE8 or 0xFF, registers[Rsp]);
            if (push) {
                words = words.SetItem(top.By - 8, opcode < 0x58 ? registers[i.Rm] : Nobody());
            } else if (opcode != 0xC3) {
                registers[i.Rm] = words.TryGetValue(top.By, out var v) ? v : Nobody();
            }
            registers[Rsp] = top with { By = top.By + (push ? -8 : 8) };
            return;
        }
        var number = new Past(Past.Number, i.Immediate);
        if (map == 0 && opcode is 0x8B or 0x88 or 0x89 or 0xC7 or 0x8D || map == 0 && opcode is >= 0xB8 and < 0xC0) {
            switch (opcode) {
                case 0x8B: registers[i.Reg] = Cut(Source()); break;  // A write of a 32-bit register clears its upper half.
                case 0x88 or 0x89: Put(registers[i.Reg]); break;
                case 0x8D when i.Base < 0: registers[i.Reg] = Nobody(); break;
                case 0x8D: registers[i.Reg] = i.Index < 0 ? Sum(registers[i.Base], i.Disp) : i.Scale == 1 || registers[i.Index].IsNumber ? Sum(Sum(registers[i.Base], registers[i.Index] with { By = registers[i.Index].By * i.Scale }), i.Disp) : Nobody(); break;
                default: Put(wide ? number : (uint)i.Immediate); break;
            }
            return;
        }
        if (map == 0 && opcode == 0xFF) {
            Put(Less(Source(), 1));
            return;
        }
        var op = map != 0 ? -1 : opcode < 0x40 ? opcode >> 3 : opcode is 0x80 or 0x81 or 0x83 ? i.Extension : -1;
        if (op >= 0) {
            var (immediate, into) = (opcode >= 0x80, (opcode & 2) != 0);
            var (x, y) = immediate ? (Source(), number) : into ? (registers[i.Reg], Source()) : (Source(), registers[i.Reg]);
            Flags = op is 5 or 7 ? new(Cut(x), Cut(y), wide) : null;
            if (op == 7) {
                return;
            }
            var made = op switch { 0 => Sum(x, y), 5 => Less(x, y), 6 when !i.Memory && !immediate && i.Reg == i.Rm => 0, _ => Nobody() };
            if (into && !immediate) {
                registers[i.Reg] = made;
            } else {
                Put(made);
            }
            return;
        }
        if (map == 0 && opcode == 0x85) {
            Flags = !i.Memory && i.Reg == i.Rm ? new(Cut(registers[i.Rm]), 0, wide) : null;
            return;
        }
        if (map == 0 && opcode == 0xC1 && !i.Memory && registers[i.Rm] is { IsNumber: true } n && i.Extension is 4 or 5) {
            registers[i.Rm] = Cut(i.Extension == 4 ? n.By << (int)i.Immediate : (long)((wide ? (ulong)n.By : (uint)n.By) >> (int)i.Immediate));
            Flags = null;
            return;
        }
        if ((uses & Uses.Sets) != 0) {
            Flags = null;
        }
        if (uses.HasFlag(Uses.RegOut) && !uses.HasFlag(Uses.RegVector)) registers[i.Reg] = Nobody();
        if (uses.HasFlag(Uses.FirstOut) && !uses.HasFlag(Uses.Vectors)) registers[i.First] = Nobody();
        if (uses.HasFlag(Uses.RmOut) && (i.Memory || general)) Put(Nobody());
        if (uses.HasFlag(Uses.AxOut)) registers[0] = Nobody();
        if (uses.HasFlag(Uses.DxOut)) registers[2] = Nobody();
        if (uses.HasFlag(Uses.CxOut)) registers[1] = Nobody();
        if (uses.HasFlag(Uses.BxOut)) registers[3] = Nobody();
    }
}
