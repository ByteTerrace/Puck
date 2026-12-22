namespace Puck.Formats;

/// <summary>
/// A type as <c>src/compiler/layout_writer.puck</c> takes it: the type records of <c>spec/layout.md</c> §4, children before parents, with zeros where the
/// descriptor says an offset. A type that is met again as the same object has one record; equal ones that are not are made one by the writer.
/// </summary>
public static class LayoutDraft {
    /// <summary>In place of a type, says that a variant holds nothing.</summary>
    const uint Nothing = 0xFFFFFFFF;

    /// <summary>Returns the records of <paramref name="root"/> and how many there are.</summary>
    public static (byte[] Records, int Count) Of(StructType root) {
        var index = new Dictionary<LType, int>(ReferenceEqualityComparer.Instance);
        var w = new ByteWriter();
        int Put(LType t) {
            if (index.TryGetValue(t, out var have)) return have;
            switch (t) {
                case ScalarType { Limits: { } b } s: b.Write(w.U8(26).U8((int)s.Kind).Zeros(2), s.Kind); break;
                case ScalarType s: w.U8((int)s.Kind).Zeros(3); break;
                case VecType v: Head(16, Put(v.Lane)).U32(v.Count); break;
                case ArrayType a: Head(17, Put(a.Element)).U32(a.Count); break;
                case PoolType p: Head(19, Put(p.Element)).U32(p.Capacity).U32(p.Start.Count).Bytes(p.Start.ToArray()); break;
                case HandleType h: w.U8(20).Zeros(3).Str(h.Pool).U32(h.Capacity); break;
                case StructType st: {
                    int[] types = [.. st.Fields.Select(f => Put(f.Type))];
                    Head(st.Facts.Count > 0 ? 27 : 18, st.Fields.Count);
                    foreach (var (f, type) in st.Fields.Zip(types)) Strings(w.Str(f.Key).Str(f.Name).U32(type).U32(0), f.Was);
                    Strings(w, st.Retired);
                    if (st.Facts.Count > 0) LayoutFact.Write(w, st.Facts);
                    break;
                }
                case EnumType e: {
                    var whole = Put(LType.Of(e.Whole));
                    int[] types = [.. e.Values.Select(v => v.Of is { } of ? Put(of) : -1)];
                    Head(24, whole).U32(e.Set ? 1 : e.Optional ? 3 : e.Holds ? 2 : 0).U32(e.Values.Count);
                    foreach (var (v, type) in e.Values.Zip(types)) Variant(e, v, type);
                    w.U32(e.Retired.Count);
                    foreach (var v in e.Retired) Variant(e, v, -1);
                    break;
                }
                default: throw new ArgumentException($"Unknown layout type `{t}`");
            }
            index.Add(t, index.Count);
            return index.Count - 1;
        }
        ByteWriter Head(int kind, int next) => w.U8(kind).Zeros(3).U32(next);
        static void Strings(ByteWriter w, Seq<string> all) {
            w.U16(all.Count);
            foreach (var s in all) w.Str(s);
        }
        void Variant(EnumType e, EnumValue v, int type) {
            Strings(w.Str(v.Key).U64(unchecked((ulong)v.Number)), v.Was);
            if (!e.Holds) return;
            w.U32(type < 0 ? Nothing : (uint)type);
            if (type >= 0) w.U32(v.Begins ? 1 : 0).U32(v.Start.Count).Bytes(v.Start.ToArray());
            Strings(w, v.Bare);
        }
        Put(root);
        return (w.ToArray(), index.Count);
    }
}
