using Puck.Formats;

namespace Puck.Pir;

/// <summary>
/// Writes out <c>hash</c> (<c>spec/arithmetic.md</c> §3): takes the bytes of the values one after the other in words of 64 bits, and calls std for what becomes of them.
/// The algorithm stands in <c>src/std/hashing/hashes.puck</c> alone.
/// </summary>
public static class Hashing {
    /// <summary>The module of std that mixes the words, and its two functions: what a hash begins from, by the seed, and the hash with one more word in it, by the hash, the word and the seed.</summary>
    public const string In = "Hashes", Start = "start", Fold = "fold_word";
    /// <summary>The names of the two in every module but <see cref="In"/> itself, also where modules are linked.</summary>
    public const string StartOutside = $"{In}.{Start}", FoldOutside = $"{In}.{Fold}";

    static readonly PType Word = PType.Of(Kind.U64), Product = PType.Of(Kind.U128);

    /// <summary>Hashes the values that hold one value of a type. <paramref name="emit"/> adds an instruction, and the last one it is asked for gives the hash.</summary>
    /// <param name="seed">A <c>u64</c> that the hash begins from, or null for none, which hashes as 0 does.</param>
    /// <param name="own">Whether the code stands in <see cref="In"/> itself, where the two functions have their bare names.</param>
    public static Value Of(IEnumerable<Value> of, Value? seed, Func<Func<Value, Instr>, string, PType, Value> emit, Func<PType, UInt128, Value> constant, bool own = false) {
        Value Op(Arith op, Value a, Value b, Mode mode = Mode.Proved) => emit(v => new Binary(v, op, mode, a, b), "h", a.Type);
        Value As(ConvertOp op, Value a, PType to) => emit(v => new Conversion(v, op, a), "h", to);
        Value Ask(string function, params Value[] args) => emit(v => new Call(new[] { v }, function, args), "h", Word);
        seed ??= constant(Word, 0);
        var h = Ask(own ? Start : StartOutside, seed);
        Value? word = null;
        var filled = 0;
        foreach (var (bits, bytes) in of.SelectMany(Pieces)) {
            if (word is not null && filled + bytes <= 8) {
                word = Op(Arith.Or, word, Op(Arith.Shl, bits, constant(Word, (UInt128)(8 * filled)), Mode.Wrap));
                filled += bytes;
                continue;
            }
            if (word is not null) Next(word);
            (word, filled) = (bits, bytes);
        }
        Next(word ?? constant(Word, 0));
        return h;

        void Next(Value w) => h = Ask(own ? Fold : FoldOutside, h, w, seed);

        // A value as numbers of 64 bits, each with how many bytes of it are its own.
        IEnumerable<(Value Bits, int Bytes)> Pieces(Value v) {
            if (v.Type.IsVector) {
                return Enumerable.Range(0, v.Type.Lanes).SelectMany(lane => Pieces(emit(x => new Extract(x, v, lane), "h", v.Type.Element)));
            }
            switch (v.Type.Kind) {
                case Kind.Bool: return [(emit(x => new Select(x, v, constant(Word, 1), constant(Word, 0)), "h", Word), 1)];
                case Kind.U128 or Kind.I128: {
                    var all = v.Type.Kind == Kind.U128 ? v : As(ConvertOp.Wrap, v, Product);
                    return [(As(ConvertOp.Wrap, all, Word), 8), (As(ConvertOp.Wrap, Op(Arith.Shr, all, constant(Product, 64)), Word), 8)];
                }
                // `-0.0 == 0.0`, so both are read as zero.
                case Kind.Float16: return Pieces(As(ConvertOp.Convert, v, PType.Of(Kind.Float32)));
                case Kind.Float32: {
                    var zero = constant(v.Type, 0);
                    var is0 = emit(x => new Compare(x, Cmp.Eq, v, zero), "h", PType.Bool);
                    return Pieces(As(ConvertOp.Raw, emit(x => new Select(x, is0, zero, v), "h", v.Type), PType.U32));
                }
                case Kind.Fixed64 or Kind.Unit64: return Pieces(As(ConvertOp.Raw, v, PType.Of(Kind.I64)));
                case Kind.Fixed32 or Kind.Snorm16: return [(Op(Arith.And, Pieces(As(ConvertOp.Convert, v, PType.Of(Kind.Fixed64))).First().Bits, constant(Word, uint.MaxValue)), 4)];
                default: {
                    var size = v.Type.Kind.Size;
                    var plain = v.Type.IsSigned ? As(ConvertOp.Wrap, v, PType.Of(size switch { 1 => Kind.U8, 2 => Kind.U16, 4 => Kind.U32, _ => Kind.U64 })) : v;
                    return [(size == 8 ? plain : As(ConvertOp.Convert, plain, Word), size)];
                }
            }
        }
    }
}
