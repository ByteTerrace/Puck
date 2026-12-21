using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// `for d in depths`, where `depths` is an array, a view or a table of numbers: the loop `for i in 0..length(depths)` with
// `d` standing for `depths[i]`. It is checked as that loop is, so what is proved of one is proved of the other, and the
// machine code is the same.
public sealed partial class Checker {
    /// <summary>
    /// Checks a walk over the elements of <paramref name="home"/>: of the table <paramref name="table"/>, or of what
    /// <paramref name="seen"/> reads, an array or a view. The element is read, never written, and is a value: a struct that holds
    /// arrays stays where it lies and is read by its index.
    /// </summary>
    Statement? Walk(Syntax s, Syntax over, Syntax home, Token m, bool pair, bool writes, Syntax body, Ty result, Expr? seen, Table? table, Func<Statement?> refused) {
        var name = s.TextOf(m);
        if (pair || writes) {
            Error("T048", over.Span, new(pair ? $"The elements of `{home.Text}` have places, not names, so the loop gives one name" : $"A loop over the elements of `{home.Text}` reads them") {
                Help = $"Count with `for i in 0..length({home.Text})`, and {(writes ? "assign" : "read")} `{home.Text}[i]`.",
            }, Stand(over.Span, "0..1"));
            return refused();
        }
        Ty element;
        Expr length;
        Statement? first = null;
        Func<Expr, Expr> read;
        if (table is not null) {
            element = Tabled(home, table.Name, home.Span);
            length = Number(table.Values.Count);
            var worth = table.Element.IsFloat ? default : table.Values.Select(v => Range.Exactly(Literals.Value(table.Element, v))).Aggregate((a, b) => a.Join(b));
            read = at => {
                current.OutsideGpu ??= (over.Span, "a table");
                var value = new TableRead(element, table.Name, at);
                return table.Element.IsFloat ? value : value with { Range = worth };
            };
        } else if (seen is MemoryRead { Type: Ty.Array array, Viewed: false } place) {
            element = array.Element;
            length = Number(array.Count);
            read = at => Remembered(array.Element, Stepped(place.At, at, new Ty.View(array.Element, false)), over.Span);
        } else if (seen is not null && See(seen) is { } view) {
            element = view.Type.Element;
            length = view.Length;
            first = view.First;
            read = at => Inside(at, 1, view.Length, "R011", over.Span, () => Outside("Index", at, name, 1, view.Length, home.Text), Stand(over.Span, "0..1"))
                ? Through(view.Type.Element, Vouch(Stepped(view.At, at, view.Type)), true) : UnknownValue;
        } else {
            return refused();
        }
        if (element is { InPlace: true } or { Packs: true } || table is not null && element is not (Ty.Plain or Ty.Enum)) {
            Error("T048", over.Span, new($"An element of `{home.Text}` is `{element}`, which is read where it lies") {
                Help = $"Count with `for i in 0..length({home.Text})`, and read `{home.Text}[i]`.",
            }, Stand(over.Span, "0..1"));
            return refused();
        }
        var trips = length.Range.IsEmpty ? BigInteger.Zero : length.Range.High;
        if (trips > uint.MaxValue) {
            Error("R009", over.Span, new("This loop may take more than `4294967295` iterations") {
                Note = $"`{home.Text}` may hold `{trips}` elements.",
                Help = $"Count with `for i in 0..length({home.Text}) bound 1024` and an `else` branch, and read `{home.Text}[i]`.",
            }, Stand(over.Span, "0..1"));
            return refused();
        }
        // The place that the loop counts with has a name that no program can write, and no length in the text, so no tool lists it.
        return Counted($"at{FunctionSymbol.Made}{s.Span.Start}", Span.At(m.Span.Start), null, body, result, Constant(Ty.U64, Plants.Has(Plants.WalkSkips) ? 1 : 0), length, length, 0, trips, (long)BigInteger.Max(1, trips), first is null ? null : [first], counter => {
            var value = read(ReadPlace(Whole(counter)));
            var each = new Variable(name, ReadOnly(element), VariableKind.Local, m.Span);
            Introduce(each);
            flow.Assign(each);
            return (each, Written(Whole(each), value));
        });
    }
}
