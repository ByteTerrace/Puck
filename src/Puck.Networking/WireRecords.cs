using System.Text;
using Puck.Maths;

namespace Puck.Networking;

/// <summary>A type whose wire codec the record generator (<c>WireRecordGenerator</c>) writes from its declaration
/// (<see cref="WireRecordAttribute"/>): the generated members implement this interface, so generic code (a section
/// holder, a checkpoint walk) can encode, size, compare, digest and print any record through its static members.</summary>
/// <typeparam name="TSelf">The record type.</typeparam>
public interface IWireRecord<TSelf> where TSelf : IWireRecord<TSelf> {
    /// <summary>Gets how many members the record sends: the length <see cref="MemberDigests"/> fills.</summary>
    static abstract int MemberCount { get; }

    /// <summary>Writes the record in its wire form. Two records that write the same bytes are the same value.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The record.</param>
    static abstract void Write(WireWriter writer, in TSelf value);
    /// <summary>Reads a record <see cref="Write"/> wrote. A malformed value latches the reader's refusal.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The record.</returns>
    static abstract TSelf Read(ref WireReader reader);
    /// <summary>Returns the bytes <see cref="Write"/> writes for a value, computed without writing it.</summary>
    /// <param name="value">The record.</param>
    /// <returns>The byte count.</returns>
    static abstract int Size(in TSelf value);
    /// <summary>Returns whether two values write the same bytes, comparing collections by content.</summary>
    /// <param name="left">The first record.</param>
    /// <param name="right">The second record.</param>
    /// <returns><see langword="true"/> when every sent member is equal.</returns>
    static abstract bool WireEquals(in TSelf left, in TSelf right);
    /// <summary>Returns the digest of the record's canonical bytes: <see cref="ProbeHash"/> over what
    /// <see cref="Write"/> writes.</summary>
    /// <param name="scratch">The writer the record is encoded into; its contents are replaced.</param>
    /// <param name="value">The record.</param>
    /// <returns>The digest.</returns>
    static abstract ulong Digest(WireWriter scratch, in TSelf value);
    /// <summary>Fills one digest per sent member, in wire order: each member's own encoding, hashed alone, so two
    /// values whose digests differ at a position differ in that member.</summary>
    /// <param name="scratch">The writer each member is encoded into; its contents are replaced.</param>
    /// <param name="value">The record.</param>
    /// <param name="digests">The digests, <see cref="MemberCount"/> long.</param>
    static abstract void MemberDigests(WireWriter scratch, in TSelf value, Span<ulong> digests);
    /// <summary>Appends the record's text form: each sent member by name, in wire order, in invariant notation.</summary>
    /// <param name="text">The text.</param>
    /// <param name="value">The record.</param>
    static abstract void AppendText(StringBuilder text, in TSelf value);
}
/// <summary>A wire record that also has a delta codec (<see cref="WireRecordAttribute.Deltas"/>).</summary>
/// <typeparam name="TSelf">The record type.</typeparam>
public interface IWireDeltaRecord<TSelf> : IWireRecord<TSelf> where TSelf : IWireDeltaRecord<TSelf> {
    /// <summary>Writes a value as its difference from a baseline the reader holds: a mask of the members that changed,
    /// then each changed member in its delta form.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="baseline">The value the reader holds.</param>
    /// <param name="value">The value.</param>
    static abstract void WriteDelta(WireWriter writer, in TSelf baseline, in TSelf value);
    /// <summary>Reads a difference <see cref="WriteDelta"/> wrote against the same baseline: the value exactly.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="baseline">The value the writer differenced against.</param>
    /// <returns>The value.</returns>
    static abstract TSelf ReadDelta(ref WireReader reader, in TSelf baseline);
}

/// <summary>Marks a type whose wire codec the record generator (<c>WireRecordGenerator</c>) writes from its declaration:
/// a top-level or nested <see langword="partial"/> struct or class whose members, in declaration order, are its wire
/// order. A positional record's members are its primary constructor's parameters; any other type's are its instance
/// fields and auto-properties. Every member is classified: <see cref="WireSentAttribute"/>,
/// <see cref="WireLocalAttribute"/> or <see cref="WireDerivedAttribute"/>, and a member with none fails the build
/// (<c>WIRE006</c>), so no member is ever sent or left out by default.</summary>
/// <remarks>The generator implements <see cref="IWireRecord{TSelf}"/>, and with <see cref="Deltas"/>
/// <see cref="IWireDeltaRecord{TSelf}"/>. It also writes the record's text form as its <c>ToString</c> (a record's
/// <c>PrintMembers</c>), a <c>WritePresentation</c>/<c>ReadPresentation</c> pair when a member declares a lossy
/// <see cref="WireSentAttribute.Presentation"/>, and with <see cref="Walk"/> a walk over its sections. A type whose only
/// member is a counted collection also gains <c>WriteTable</c>, which writes the same bytes from a span.</remarks>
[AttributeUsage(validOn: (AttributeTargets.Struct | AttributeTargets.Class), Inherited = false)]
public sealed class WireRecordAttribute : Attribute {
    /// <summary>Gets a value indicating whether the generator also writes the record's delta codec: a mask with one
    /// bit per member (or per group of members sharing one), then each changed member in its delta form.</summary>
    public bool Deltas { get; init; }
    /// <summary>Gets the name of a static method of the record, taking the <see cref="WireReader"/> by reference and
    /// the read value by <see langword="in"/>, that refuses what is consistent only across members. The reader and the
    /// delta reader call it on every value they read.</summary>
    public string? Check { get; init; }
    /// <summary>Gets a visitor interface with one generic method <c>Visit&lt;T&gt;(ref T)</c>. The generator writes
    /// <c>Walk&lt;TVisitor&gt;(ref TSelf, ref TVisitor)</c>, which visits, in declaration order, every member whose type
    /// meets the method's constraints, descending into a member that is itself a wire record struct: one walk, stated
    /// once by the declaration.</summary>
    public Type? Walk { get; init; }
}
/// <summary>Classifies a member as sent: written in the form its type implies, or the form a <see cref="WireLeafAttribute"/>
/// names.</summary>
[AttributeUsage(validOn: (AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter), Inherited = false)]
public sealed class WireSentAttribute : Attribute {
    /// <summary>Gets the largest admitted byte count of a string, or element count of a counted collection. The writer
    /// throws above it, as a caller defect, and the reader refuses above it before it allocates. Every string and
    /// collection declares this or <see cref="Count"/>.</summary>
    public int Cap { get; init; }
    /// <summary>Gets whether a variable collection uses an unsigned 16-bit count. Its declared cap must fit
    /// that width. The default count is a 32-bit integer.</summary>
    public bool Count16 { get; init; }
    /// <summary>Gets a collection's exact element count, written with no count before it: the elements present, then
    /// default elements up to the count. The writer throws on a longer collection.</summary>
    public int Count { get; init; }
    /// <summary>Gets the cap of every string the member holds in its elements, its tuples and its dictionary pairs,
    /// which cannot carry a declaration of their own.</summary>
    public int StringCap { get; init; }
    /// <summary>Gets the cap of every collection the member holds in its elements, its tuples and its dictionary
    /// pairs.</summary>
    public int ElementCap { get; init; }
    /// <summary>Gets how the member's strings, its own and those it holds, encode their characters.</summary>
    public WireText Text { get; init; }
    /// <summary>Gets a value indicating whether the member travels under the delta mask bit of the member declared
    /// before it.</summary>
    public bool SharesMask { get; init; }
    /// <summary>Gets the member's delta form, where its type's default is not wanted.</summary>
    public WireDeltaForm Delta { get; init; }
    /// <summary>Gets the lossy form the member takes in the record's presentation codec, for a member no simulator
    /// reads. <see cref="WirePresentation.Exact"/>, the default, sends it as the binary codec does.</summary>
    public WirePresentation Presentation { get; init; }
}
/// <summary>Marks a member that is never sent: a reader defaults it.</summary>
/// <param name="reason">The reason the member is not part of the record's wire form.</param>
[AttributeUsage(validOn: (AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter), Inherited = false)]
public sealed class WireLocalAttribute(string reason) : Attribute {
    /// <summary>Gets the reason the member is not part of the record's wire form.</summary>
    public string Reason { get; } = reason;
}
/// <summary>Marks a member that is never sent because it is a function of members that are: a reader rebuilds it by
/// calling the named static method of the record, whose parameters are sent members matched by name.</summary>
/// <param name="method">The name of the static method that rebuilds the member.</param>
[AttributeUsage(validOn: (AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter), Inherited = false)]
public sealed class WireDerivedAttribute(string method) : Attribute {
    /// <summary>Gets the name of the static method that rebuilds the member.</summary>
    public string Method { get; } = method;
}
/// <summary>How a changed member travels in a record's delta.</summary>
public enum WireDeltaForm : byte {
    /// <summary>The form the member's type implies: <see cref="Difference"/> for a fixed-point member,
    /// <see cref="Nested"/> for a record with deltas, <see cref="Elements"/> for a counted collection of them, and
    /// <see cref="Replace"/> for everything else.</summary>
    Implied,
    /// <summary>The member is written whole.</summary>
    Replace,
    /// <summary>Each lane travels as its wrapping difference from the baseline at a variable width. Single-precision
    /// values difference their IEEE words, with a mask bit per component of a vector or quaternion.</summary>
    Difference,
    /// <summary>A record with deltas travels as its own delta against the baseline's. An inline shape shares the
    /// enclosing mask, with its members in declaration order.</summary>
    Nested,
    /// <summary>A counted collection of records with deltas travels, when its count equals the baseline's, as a mask of
    /// the elements that changed and each changed element's delta; otherwise whole.</summary>
    Elements,
}
/// <summary>The lossy form a member takes in a record's presentation codec.</summary>
public enum WirePresentation : byte {
    /// <summary>The member is sent exactly, as the binary codec sends it.</summary>
    Exact,
    /// <summary>Each fixed-point lane is sent as a single-precision float: a relative error of at most 2^-24 of the
    /// lane's magnitude, presentation only.</summary>
    Single,
}
/// <summary>How a string member's characters are encoded.</summary>
public enum WireText : byte {
    /// <summary>UTF-8 behind a 16-bit byte length.</summary>
    Utf8,
    /// <summary>The UTF-16 code units behind a 32-bit byte length, for text that may hold an isolated surrogate, which
    /// UTF-8 cannot carry.</summary>
    Utf16,
}
/// <summary>Bounds a member's value by a predicate: the writer throws on a value it refuses, and the reader refuses one
/// after reading or reconstructing it.</summary>
/// <param name="type">The type that declares the predicate.</param>
/// <param name="method">The name of a static method taking the member's value and returning whether it is admitted.</param>
[AttributeUsage(validOn: (AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter), Inherited = false)]
public sealed class WireCheckAttribute(Type type, string method) : Attribute {
    /// <summary>Gets the type that declares the predicate.</summary>
    public Type Type { get; } = type;
    /// <summary>Gets the name of the predicate.</summary>
    public string Method { get; } = method;
}
/// <summary>Names the hand-written codec of a type whose form a record cannot state (a validated or conditional
/// encoding, or a type converted in a later step), so a member of that type is sent through it. On an assembly it
/// declares the form of <see cref="Type"/> for every record in the assembly; on a sent member, for that member alone.</summary>
/// <remarks>The writer is a static method taking the <see cref="WireWriter"/> first and the value second; the reader a
/// static method taking the <see cref="WireReader"/> by reference, and optionally a <c>string field</c> the generator
/// fills with the member's name; the sizer a static method taking the value and returning the exact bytes the writer
/// writes. A codec whose value parameter is nullable writes its own presence.</remarks>
[AttributeUsage(validOn: (AttributeTargets.Assembly | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter), AllowMultiple = true, Inherited = false)]
public sealed class WireLeafAttribute : Attribute {
    /// <summary>Initializes a new instance of the <see cref="WireLeafAttribute"/> class for a member.</summary>
    /// <param name="codec">The type that declares the writer, the reader and the sizer.</param>
    /// <param name="write">The writer's name.</param>
    /// <param name="read">The reader's name.</param>
    /// <param name="size">The sizer's name.</param>
    /// <param name="minimumBytes">The fewest bytes the writer writes for any value, which a reader checks a count of
    /// these against before it allocates.</param>
    public WireLeafAttribute(Type codec, string write, string read, string size, int minimumBytes) {
        Codec = codec;
        Write = write;
        Read = read;
        Size = size;
        MinimumBytes = minimumBytes;
    }
    /// <summary>Initializes a new instance of the <see cref="WireLeafAttribute"/> class for an assembly.</summary>
    /// <param name="type">The type whose form this declares.</param>
    /// <param name="codec">The type that declares the writer, the reader and the sizer.</param>
    /// <param name="write">The writer's name.</param>
    /// <param name="read">The reader's name.</param>
    /// <param name="size">The sizer's name.</param>
    /// <param name="minimumBytes">The fewest bytes the writer writes for any value.</param>
    public WireLeafAttribute(Type type, Type codec, string write, string read, string size, int minimumBytes) : this(codec: codec, minimumBytes: minimumBytes, read: read, size: size, write: write) => Type = type;

    /// <summary>Gets the type whose form an assembly-level declaration states, or <see langword="null"/> on a member.</summary>
    public Type? Type { get; }
    /// <summary>Gets the type that declares the writer and the sizer, and the reader unless <see cref="ReadCodec"/>
    /// names another.</summary>
    public Type Codec { get; }
    /// <summary>Gets the type that declares the reader when it is not <see cref="Codec"/>.</summary>
    public Type? ReadCodec { get; init; }
    /// <summary>Gets a value indicating whether a member's leaf names the form of each element the member's collection
    /// holds rather than of the member's own value.</summary>
    public bool Elements { get; init; }
    /// <summary>Gets the writer's name.</summary>
    public string Write { get; }
    /// <summary>Gets the reader's name.</summary>
    public string Read { get; }
    /// <summary>Gets the sizer's name.</summary>
    public string Size { get; }
    /// <summary>Gets the fewest bytes the writer writes for any value.</summary>
    public int MinimumBytes { get; }
}
/// <summary>Embeds a positional record in primary constructor order. Members are sent by default unless
/// <see cref="RequireClassification"/> requires the record to classify each one explicitly.</summary>
/// <param name="type">The positional record type.</param>
[AttributeUsage(validOn: AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
public sealed class WireShapeAttribute(Type type) : Attribute {
    /// <summary>Gets the positional record type.</summary>
    public Type Type { get; } = type;
    /// <summary>Gets whether every parameter must be marked sent, local or derived as for a wire record. Such a
    /// shape also prints its sent members by name.</summary>
    public bool RequireClassification { get; init; }
    /// <summary>Gets the cap of every string and collection member of the shape, which its declaration cannot carry,
    /// unless a <see cref="WireShapeMemberAttribute"/> states the member's own.</summary>
    public int Cap { get; init; }
    /// <summary>Gets the type that declares <see cref="Check"/>.</summary>
    public Type? CheckHost { get; init; }
    /// <summary>Gets the name of a static method of <see cref="CheckHost"/>, taking the <see cref="WireReader"/> by
    /// reference and the read value by <see langword="in"/>, that refuses what is consistent only across members. A
    /// reader calls it on every value of the shape it reads.</summary>
    public string? Check { get; init; }
}
/// <summary>States the caps and text form of one member of a <see cref="WireShapeAttribute"/> type, which the member's
/// own declaration, in another assembly, cannot carry.</summary>
/// <param name="type">The shape type.</param>
/// <param name="member">The member's name.</param>
[AttributeUsage(validOn: AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
public sealed class WireShapeMemberAttribute(Type type, string member) : Attribute {
    /// <summary>Gets the shape type.</summary>
    public Type Type { get; } = type;
    /// <summary>Gets the member's name.</summary>
    public string Member { get; } = member;
    /// <summary>Gets the member's cap, as <see cref="WireSentAttribute.Cap"/> states it.</summary>
    public int Cap { get; init; }
    /// <summary>Gets the cap of the strings the member holds, as <see cref="WireSentAttribute.StringCap"/> states it.</summary>
    public int StringCap { get; init; }
    /// <summary>Gets the cap of the collections the member holds, as <see cref="WireSentAttribute.ElementCap"/> states it.</summary>
    public int ElementCap { get; init; }
    /// <summary>Gets how the member's strings encode their characters.</summary>
    public WireText Text { get; init; }
}
/// <summary>Gives a case of a closed union its tag. A union is an abstract <see cref="WireRecordAttribute"/> record
/// whose cases are the record types nested in it that derive from it; each case is itself a wire record and carries a
/// tag no other case of the union carries. The union's writer writes the tag, then the case.</summary>
/// <param name="tag">The case's tag.</param>
[AttributeUsage(validOn: AttributeTargets.Class, Inherited = false)]
public sealed class WireTagAttribute(byte tag) : Attribute {
    /// <summary>Gets the case's tag.</summary>
    public byte Tag { get; } = tag;
}
/// <summary>What generated record codecs share: the content comparisons a delta mask is computed with, the digest of an
/// encoding, the size of a string, and the writer-side refusals that mirror the reader's.</summary>
public static class WireRecordSupport {
    /// <summary>Returns whether two spans hold equal elements, compared by their type's default equality.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="left">The first span.</param>
    /// <param name="right">The second span.</param>
    /// <returns><see langword="true"/> when the spans have one length and equal elements.</returns>
    public static bool Same<T>(ReadOnlySpan<T> left, ReadOnlySpan<T> right) => left.SequenceEqual(other: right, comparer: null);
    /// <summary>Returns whether two lists hold equal elements, compared by their type's default equality; a
    /// <see langword="null"/> list holds none.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="left">The first list, or <see langword="null"/>.</param>
    /// <param name="right">The second list, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the lists have one count and equal elements.</returns>
    public static bool Same<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) {
        if (ReferenceEquals(objA: left, objB: right)) {
            return true;
        }

        var count = (left?.Count ?? 0);

        if (count != (right?.Count ?? 0)) {
            return false;
        }
        for (var index = 0; (index < count); index++) {
            if (!EqualityComparer<T>.Default.Equals(x: left![index], y: right![index])) {
                return false;
            }
        }
        return true;
    }
    /// <summary>Returns whether two spans hold equal elements, compared by the given comparison: the form for elements
    /// whose own equality does not compare what they hold (collections, records holding collections).</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="left">The first span.</param>
    /// <param name="right">The second span.</param>
    /// <param name="same">The comparison of two elements.</param>
    /// <returns><see langword="true"/> when the spans have one length and pairwise equal elements.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="same"/> is <see langword="null"/>.</exception>
    public static bool Same<T>(ReadOnlySpan<T> left, ReadOnlySpan<T> right, Func<T, T, bool> same) {
        ArgumentNullException.ThrowIfNull(argument: same);
        if (left.Length != right.Length) { return false; }
        for (var index = 0; (index < left.Length); index++) {
            if (!same(arg1: left[index], arg2: right[index])) { return false; }
        }
        return true;
    }
    /// <summary>Returns whether two lists hold equal elements, compared by the given comparison; a
    /// <see langword="null"/> list holds none.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="left">The first list, or <see langword="null"/>.</param>
    /// <param name="right">The second list, or <see langword="null"/>.</param>
    /// <param name="same">The comparison of two elements.</param>
    /// <returns><see langword="true"/> when the lists have one count and pairwise equal elements.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="same"/> is <see langword="null"/>.</exception>
    public static bool Same<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right, Func<T, T, bool> same) {
        ArgumentNullException.ThrowIfNull(argument: same);
        if (ReferenceEquals(objA: left, objB: right)) { return true; }

        var count = (left?.Count ?? 0);

        if (count != (right?.Count ?? 0)) { return false; }
        for (var index = 0; (index < count); index++) {
            if (!same(arg1: left![index], arg2: right![index])) { return false; }
        }
        return true;
    }
    /// <summary>Returns whether two dictionaries hold the same keys with equal values; a <see langword="null"/>
    /// dictionary holds none.</summary>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="left">The first dictionary, or <see langword="null"/>.</param>
    /// <param name="right">The second dictionary, or <see langword="null"/>.</param>
    /// <param name="same">The comparison of two values, or <see langword="null"/> for their type's default equality.</param>
    /// <returns><see langword="true"/> when both hold one key set and every key's values are equal.</returns>
    public static bool Same<TKey, TValue>(IReadOnlyDictionary<TKey, TValue>? left, IReadOnlyDictionary<TKey, TValue>? right, Func<TValue, TValue, bool>? same = null) {
        if (ReferenceEquals(objA: left, objB: right)) { return true; }
        if ((left?.Count ?? 0) != (right?.Count ?? 0)) { return false; }
        if (left is null) { return true; }
        foreach (var pair in left) {
            if (!right!.TryGetValue(key: pair.Key, value: out var other)) { return false; }
            if (!((same is null) ? EqualityComparer<TValue>.Default.Equals(x: pair.Value, y: other) : same(arg1: pair.Value, arg2: other))) { return false; }
        }
        return true;
    }
    /// <summary>Returns a dictionary's keys in ascending order: the order its wire form writes its pairs in.</summary>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="map">The dictionary, or <see langword="null"/> for none.</param>
    /// <param name="comparer">The key order.</param>
    /// <returns>The keys, sorted.</returns>
    public static TKey[] SortedKeys<TKey, TValue>(IReadOnlyDictionary<TKey, TValue>? map, IComparer<TKey> comparer) {
        if ((map is null) || (map.Count == 0)) { return []; }

        var keys = new TKey[map.Count];
        var index = 0;

        foreach (var key in map.Keys) { keys[index++] = key; }
        Array.Sort(array: keys, comparer: comparer);
        return keys;
    }
    /// <summary>Returns the bytes <see cref="WireWriter.WriteUtf16String"/> writes for a string.</summary>
    /// <param name="value">The string; <see langword="null"/> takes what an empty string takes.</param>
    /// <returns>The byte count.</returns>
    public static int Utf16StringSize(string? value) => (sizeof(int) + ((value?.Length ?? 0) * sizeof(char)));
    /// <summary>Returns the digest of what a writer holds: <see cref="ProbeHash.Compute(ReadOnlySpan{byte})"/> over its
    /// written bytes, the one digest a record's encoding is folded by.</summary>
    /// <param name="writer">The writer.</param>
    /// <returns>The digest.</returns>
    public static ulong Digest(WireWriter writer) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        return ProbeHash.Compute(values: writer.WrittenSpan);
    }
    /// <summary>Encodes a record into an array of exactly the bytes its writer writes, sized before it is written.</summary>
    /// <typeparam name="T">The record type.</typeparam>
    /// <param name="value">The record.</param>
    /// <returns>The encoding.</returns>
    public static byte[] Encode<T>(in T value) where T : IWireRecord<T> {
        var writer = new WireWriter(capacity: T.Size(value: in value));

        T.Write(writer: writer, value: in value);
        return writer.ToArray();
    }
    /// <summary>Decodes a record that fills its bytes exactly (<see cref="Encode{T}"/>'s inverse): a malformed record, a
    /// truncated one or bytes after it refuse.</summary>
    /// <typeparam name="T">The record type.</typeparam>
    /// <param name="bytes">The encoding.</param>
    /// <param name="value">The record when the bytes decode exactly; default otherwise.</param>
    /// <param name="failure">What refused the bytes; default on success.</param>
    /// <returns><see langword="true"/> when the bytes decode exactly.</returns>
    public static bool TryDecode<T>(ReadOnlySpan<byte> bytes, out T value, out WireFailure failure) where T : IWireRecord<T> {
        var reader = new WireReader(bytes: bytes);
        var decoded = T.Read(reader: ref reader);

        if (!reader.TryFinish(failure: out failure)) {
            value = default!;
            return false;
        }
        value = decoded;
        return true;
    }
    [ThreadStatic] private static WireWriter? MeasureScratch;
    /// <summary>Returns the exact bytes a hand-written leaf writer writes for a value, by writing it into a reused
    /// scratch writer: the sizer of a leaf whose layout has no closed form (a nested codec with its own tables). It
    /// costs one extra write of the value, so a leaf whose size has a closed form computes it instead.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="write">The leaf writer.</param>
    /// <returns>The byte count.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="write"/> is <see langword="null"/>.</exception>
    public static int MeasuredSize<T>(T value, Action<WireWriter, T> write) {
        ArgumentNullException.ThrowIfNull(argument: write);

        // A writer that itself measures a nested leaf takes a fresh scratch, so the outer measurement is not reset.
        var scratch = (MeasureScratch ?? new WireWriter());

        MeasureScratch = null;
        var measured = 0;

        try {
            scratch.Reset();
            write(arg1: scratch, arg2: value);
            measured = scratch.Length;
            return measured;
        } finally {
            scratch.Reset();
            // A scratch grown past a small leaf is dropped rather than held by the thread.
            MeasureScratch = ((measured <= MaxRetainedMeasureBytes) ? scratch : null);
        }
    }
    private const int MaxRetainedMeasureBytes = (64 * 1024);
    /// <summary>Returns the bytes a UTF-8 string takes behind its 16-bit length.</summary>
    /// <param name="value">The string; <see langword="null"/> takes what an empty string takes.</param>
    /// <returns>The byte count.</returns>
    public static int StringSize(string? value) => (sizeof(ushort) + Encoding.UTF8.GetByteCount(s: (value ?? string.Empty)));
    /// <summary>Returns the bytes <see cref="WireWriter.WriteNullableString"/> writes: its presence byte, then the
    /// string when present.</summary>
    /// <param name="value">The string, or <see langword="null"/>.</param>
    /// <returns>The byte count.</returns>
    public static int NullableStringSize(string? value) => (1 + ((value is null) ? 0 : StringSize(value: value)));
    /// <summary>Returns whether a string holds at least one character: the predicate a member that must name something
    /// declares (<see cref="WireCheckAttribute"/>).</summary>
    /// <param name="value">The string.</param>
    /// <returns><see langword="true"/> when the string is neither <see langword="null"/> nor empty.</returns>
    public static bool IsNonEmpty(string? value) => !string.IsNullOrEmpty(value: value);
    /// <summary>Appends a string's text form: quoted, or <c>null</c>.</summary>
    /// <param name="text">The text.</param>
    /// <param name="value">The string.</param>
    public static void AppendString(StringBuilder text, string? value) {
        ArgumentNullException.ThrowIfNull(argument: text);
        _ = ((value is null) ? text.Append(value: "null") : text.Append(value: '"').Append(value: value).Append(value: '"'));
    }
    /// <summary>Throws for a collection longer than its cap: the reader would refuse it, so writing it is a defect.</summary>
    /// <param name="field">The member's name.</param>
    /// <param name="count">The collection's element count.</param>
    /// <param name="maximum">The cap.</param>
    /// <exception cref="InvalidOperationException"><paramref name="count"/> exceeds <paramref name="maximum"/>.</exception>
    public static void RequireCount(string field, int count, int maximum) {
        if (count > maximum) {
            throw new InvalidOperationException(message: $"{field} holds {count} elements; its cap is {maximum}");
        }
    }
    /// <summary>Throws for a string longer than its cap: the reader would refuse it, so writing it is a defect.</summary>
    /// <param name="field">The member's name.</param>
    /// <param name="value">The string.</param>
    /// <param name="maximum">The cap, in encoded bytes.</param>
    /// <exception cref="InvalidOperationException"><paramref name="value"/> encodes to more than <paramref name="maximum"/> bytes.</exception>
    public static void RequireString(string field, string? value, int maximum) {
        if ((value is not null) && (Encoding.UTF8.GetByteCount(s: value) > maximum)) {
            throw new InvalidOperationException(message: $"{field} encodes to more than its {maximum}-byte cap");
        }
    }
    /// <summary>Throws for a value its reader would refuse (an enum value its type does not declare, a value its
    /// member's predicate refuses): writing it is a defect.</summary>
    /// <param name="field">The member's name.</param>
    /// <param name="holds">Whether the value is one the reader admits.</param>
    /// <param name="refusal">The refusal, completing the sentence that starts with the member's name.</param>
    /// <exception cref="InvalidOperationException"><paramref name="holds"/> is <see langword="false"/>.</exception>
    public static void Require(string field, bool holds, string refusal) {
        if (!holds) {
            throw new InvalidOperationException(message: $"{field} {refusal}");
        }
    }
}
