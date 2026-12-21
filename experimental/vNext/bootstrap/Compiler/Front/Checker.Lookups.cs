using System.Buffers.Binary;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// A loop over a constant table that leaves at the first row whose text is one given before the loop starts at that row: a table of slots that the text's
// first eight bytes and its length hash to tells which row it is, and a test of that row says whether it is the one. The rows before it are those whose
// text is another, so the loop does what it did, only from there.
public sealed partial class Checker {
    /// <summary>A text that a table's row holds, read at <paramref name="At"/>: the table, and the column of its start.</summary>
    sealed record RowText(string Table, int Column, Expr At);
    /// <summary>The texts that <see cref="Row"/> read from tables, by the view that it made.</summary>
    readonly Dictionary<Expr, RowText> rowTexts = new(ReferenceEqualityComparer.Instance);
    /// <summary>The comparisons of such a text with another view: the row, and the other view's place and length.</summary>
    readonly Dictionary<Expr, (RowText Row, Expr At, Expr Length)> textTests = new(ReferenceEqualityComparer.Instance);

    /// <summary>What a table's lookup needs: where the slots are, the bits of a slot, its multiplier, and the first eight bytes of each row's text.</summary>
    sealed record Slots(Table Rows, Table Words, int Bits, ulong Times, int Longest, int Count);
    readonly Dictionary<(string, int), Slots?> slots = [];

    /// <summary>The fewest rows for which the lookup is made. Fewer are as quickly compared one by one.</summary>
    const int FewestRows = 8;
    /// <summary>Multipliers tried for each size of the table of slots, from the smallest that holds a slot for each row to eight times that.</summary>
    const int Tries = 1 << 16;

    /// <summary>Notes that <paramref name="answer"/> compares the text of a row with the view at <paramref name="at"/> with <paramref name="length"/> elements.</summary>
    void Compared(Expr answer, Expr side, Expr at, Expr length, Ty.View type) {
        if (rowTexts.TryGetValue(side, out var row) && type.Stride == 1) textTests[answer] = (row, at, length);
    }

    /// <summary>The loop as it was, or one that starts at the row where it would leave first.</summary>
    Count Looked(Count c) {
        if (where == Where.Shader || c is not { First: Literal { Range.Low.IsZero: true }, Last: Literal last, Body: [Branch { Else.Count: 0, Then: [.., Leave or Break] } b] }) return c;
        var test = b.Condition is Logic { And: true } both ? both.A : b.Condition;
        if (!textTests.TryGetValue(test, out var found) || found.Row.At is not Read { Place.Root: var counter } || counter != c.Counter
            || Escapes.Within(found.At, Reads) || Escapes.Within(found.Length, Reads) || wide[found.Row.Table] is not { Pool: { } pool } table || last.Range.Low != table.Count
            || SlotsOf(found.Row.Table, found.Row.Column) is not { } slot) return c;
        Did(new KeptBody.Deed.Looked(found.Row.Table, found.Row.Column));
        return c with { First = In(Start(table, found.Row.Column, slot, pool, found.At, found.Length), c.Counter.Type) };

        bool Reads(Expr e) => e is Read { Place.Root: var v } && v == c.Counter;
    }

    /// <summary>The slots of a table's texts in one column, made once, or null where no lookup pays or none is found.</summary>
    Slots? SlotsOf(string name, int column) {
        if (slots.TryGetValue((name, column), out var known)) return known;
        var table = wide[name];
        var (starts, lengths, pool) = (table.Columns[column].Values, table.Columns[column + 1].Values, table.Pool!.Values.Select(v => (byte)v).ToArray());
        byte[] Of(int row) => pool.AsSpan((int)starts[row], (int)lengths[row]).ToArray();
        // The first row of each text: that is where the loop leaves.
        var first = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var row = 0; row < table.Count; row++) {
            if (Plants.Has(Plants.LaterRow)) first[System.Convert.ToHexString(Of(row))] = row;
            else first.TryAdd(System.Convert.ToHexString(Of(row)), row);
        }
        var keys = first.Values.Order().Select(row => (Row: row, Word: Word(Of(row)), Length: (ulong)lengths[row])).ToList();
        Slots? made = null;
        // Two texts that begin with the same eight bytes and are as long cannot have slots of their own.
        if (table.Count >= FewestRows && table.Count < ushort.MaxValue && keys.DistinctBy(k => (k.Word, k.Length)).Count() == keys.Count) {
            var random = Pcg32.Seed(BitConverter.ToUInt64(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name))), 3);
            for (var bits = Math.Max(1, BitOperations.Log2((uint)keys.Count - 1) + 1); bits <= 16 && made is null; bits++) {
                for (var tried = 0; tried < Tries && made is null; tried++) {
                    var times = ((ulong)random.Next() << 32 | random.Next()) | 1;
                    var taken = new int[1 << bits];
                    if (keys.All(k => taken[Slot(k.Word, k.Length, times, bits)]++ == 0)) {
                        var rows = new UInt128[1 << bits];
                        foreach (var k in keys) rows[Slot(k.Word, k.Length, times, bits)] = (UInt128)(k.Row + 1);
                        var kind = table.Count < byte.MaxValue ? Kind.U8 : Kind.U16;
                        made = new(new Table($"{name}{FunctionSymbol.Made}slots{column}", PType.Of(kind), rows),
                            new Table($"{name}{FunctionSymbol.Made}words{column}", PType.Of(Kind.U64), [.. Enumerable.Range(0, table.Count).Select(r => (UInt128)Word(Of(r)))]),
                            bits, times, keys.Max(k => (int)k.Length), table.Count);
                        module.Tables.Add(made.Rows);
                        module.Tables.Add(made.Words);
                    }
                }
            }
        }
        slots.Add((name, column), made);
        return made;

        static ulong Word(byte[] text) {
            Span<byte> eight = stackalloc byte[8];
            text.AsSpan(0, Math.Min(8, text.Length)).CopyTo(eight);
            return BinaryPrimitives.ReadUInt64LittleEndian(eight);
        }
    }

    static int Slot(ulong word, ulong length, ulong times, int bits) => (int)(unchecked((word + length) * times) >> (64 - bits));

    /// <summary>The row whose text is the one at <paramref name="at"/>, or the number of rows if none is.</summary>
    Expr Start(Wide table, int column, Slots slot, Table pool, Expr at, Expr length) {
        var steps = new List<Statement>();
        Expr Named(Expr e) {
            var (store, name) = Keep(e);
            steps.Add(store);
            return name with { Range = e.Range };
        }
        var count = Named(length);
        var none = Constant(Ty.U32, slot.Count);
        Expr Load(Ty type, Expr past) => new MemoryRead(type, past is Literal { Range.Low.IsZero: true } ? at : new Advance(at, past)) { Viewed = true };
        Expr Wide(Ty from, Expr e) => new Cast(Ty.U64, ConvertOp.Convert, e) { Range = Range.Of(from.Pir!) };
        // What is left past `by` bytes, where the text has from `by` to `most` of them, as the tests on the way say.
        Expr Less(int by, int most) => new Operate(Ty.U64, Arith.Sub, Mode.Proved, count, Number(by)) { Range = new(0, most - by) };
        Expr Shifted(Expr e, Expr by) => new Operate(Ty.U64, Arith.Shl, Mode.Wrap, e, by);
        Expr AtLeast(int n) => new Comparison(Cmp.Ge, count, Number(n));
        // Its first eight bytes, with zeros past its end: two loads that overlap where it is shorter, so that no byte past it is read.
        Expr Halves(Ty type, int size) => new Operate(Ty.U64, Arith.Or, Mode.Proved, Wide(type, Load(type, Number(0))),
            Shifted(Wide(type, Load(type, Less(size, 2 * size - 1))), new Operate(Ty.U64, Arith.Mul, Mode.Proved, Less(size, 2 * size - 1), Number(8)) { Range = new(0, 8 * (size - 1)) }));
        var word = Named(new Choose(Ty.U64, AtLeast(8), Load(Ty.U64, Number(0)),
            new Choose(Ty.U64, AtLeast(4), Halves(Ty.U32, 4),
                new Choose(Ty.U64, AtLeast(2), Halves(new Ty.Plain(PType.Of(Kind.U16)), 2),
                    new Choose(Ty.U64, AtLeast(1), Wide(Byte, Load(Byte, Number(0))), Number(0))))));
        var key = new Operate(Ty.U64, Arith.Shr, Mode.Proved, new Operate(Ty.U64, Arith.Mul, Mode.Wrap, new Operate(Ty.U64, Arith.Add, Mode.Wrap, word, count), Number(slot.Times)), Number(64 - slot.Bits)) { Range = new(0, (1 << slot.Bits) - 1) };
        var rowType = new Ty.Plain(slot.Rows.Element);
        var found = Named(new Choose(rowType, new Comparison(Cmp.Gt, count, Number(slot.Longest)), Constant(rowType, 0), new TableRead(rowType, slot.Rows.Name, key) { Range = new(0, slot.Count) }));
        var row = new Operate(rowType, Arith.Sub, Mode.Proved, found, Constant(rowType, 1)) { Range = new(0, slot.Count - 1) };
        Expr Column(Table t) => In(new TableRead(new Ty.Plain(t.Element), t.Name, row) { Range = new(t.Values.Min(v => (BigInteger)v), t.Values.Max(v => (BigInteger)v)) }, Ty.U64);
        Expr same = new Comparison(Cmp.Eq, Column(table.Columns[column + 1]), count);
        same = new Logic(true, same, new Comparison(Cmp.Eq, Column(slot.Words), word));
        if (slot.Longest > 8) {
            var rest = new Invoke(new Callee.Local(Matching()), [new Advance(at, Number(8)), new Advance(new Advance(new SymbolAddress(pool.Name), Column(table.Columns[column])), Number(8)), Less(8, slot.Longest)]);
            current.Calls.Add((Matching(), current.Syntax.Span));
            same = new Logic(true, same, new Logic(false, new Comparison(Cmp.Le, count, Number(8)), rest));
        }
        // The loop asks again whether the row is the one, and goes on past it if not: only a start past the row would be wrong.
        Expr start = In(row, Ty.U32);
        if (Plants.Has(Plants.RowPast)) start = new Operate(Ty.U32, Arith.Add, Mode.Proved, start, Constant(Ty.U32, 1)) { Range = new(1, slot.Count) };
        var answer = new Choose(Ty.U32, new Logic(true, new Comparison(Cmp.Ne, found, Constant(rowType, 0)), same), start, none) { Range = new(0, slot.Count) };
        return new Sequence(steps.ToArray(), answer) { Range = answer.Range };
    }
}
