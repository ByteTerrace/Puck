namespace Puck.Networking;

/// <summary>Marks a type whose wire codec the record generator (<c>WireRecordGenerator</c>) writes from its declaration:
/// a top-level or nested <see langword="partial"/> struct or class whose members, in declaration order, are its wire
/// order. A positional record's members are its primary constructor's parameters; any other type's are its instance
/// fields and auto-properties. Every member is sent in the form its type implies unless it is marked
/// <see cref="WireLocalAttribute"/> or <see cref="WireDerivedAttribute"/>, so no member is ever left out silently; a
/// member with no form fails the build.</summary>
/// <remarks>The generator adds <c>Write</c>, <c>Read</c>, an exact <c>Size</c> and <c>WireEquals</c>, and with
/// <see cref="Deltas"/> a <c>WriteDelta</c> and <c>ReadDelta</c> against a baseline. A type whose only member is a
/// counted collection also gains <c>WriteTable</c>, which writes the same bytes from a span.</remarks>
[AttributeUsage(validOn: (AttributeTargets.Struct | AttributeTargets.Class), Inherited = false)]
public sealed class WireRecordAttribute : Attribute {
    /// <summary>Gets a value indicating whether the generator also writes the record's delta codec: a mask with one
    /// bit per member (or per group of members sharing one), then each changed member in its delta form.</summary>
    public bool Deltas { get; init; }
}
/// <summary>Bounds a string's encoded bytes or a collection's element count. The writer throws above it, as a caller
/// defect, and the reader refuses above it before it allocates.</summary>
/// <param name="maximum">The largest admitted byte count of a string, or element count of a collection.</param>
[AttributeUsage(validOn: (AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter), Inherited = false)]
public sealed class WireCapAttribute(int maximum) : Attribute {
    /// <summary>Gets the largest admitted byte count of a string, or element count of a collection.</summary>
    public int Maximum { get; } = maximum;
}
/// <summary>Gives a collection an exact element count, written with no count before it: the elements present, then
/// default elements up to the count. The writer throws on a longer collection.</summary>
/// <param name="count">The element count.</param>
[AttributeUsage(validOn: (AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter), Inherited = false)]
public sealed class WireCountAttribute(int count) : Attribute {
    /// <summary>Gets the element count.</summary>
    public int Count { get; } = count;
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
/// <summary>Puts a member under the delta mask bit of the member declared before it, so the two travel together.</summary>
[AttributeUsage(validOn: (AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter), Inherited = false)]
public sealed class WireSharesMaskAttribute : Attribute;
/// <summary>How a changed member travels in a record's delta.</summary>
public enum WireDeltaForm : byte {
    /// <summary>The member is written whole. The default for every member but a fixed-point one.</summary>
    Replace,
    /// <summary>Each 64-bit lane travels as its wrapping difference from the baseline at a variable width; the reader
    /// adds it back, which is exact for every pair of values. The default for a fixed-point member.</summary>
    Difference,
}
/// <summary>Declares a member's delta form where its type's default is not wanted.</summary>
/// <param name="form">The delta form.</param>
[AttributeUsage(validOn: (AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter), Inherited = false)]
public sealed class WireDeltaAttribute(WireDeltaForm form) : Attribute {
    /// <summary>Gets the delta form.</summary>
    public WireDeltaForm Form { get; } = form;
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
/// declares the form of <see cref="Type"/> for every record in the assembly; on a member, for that member alone.</summary>
/// <remarks>The writer is a static method taking the <see cref="WireWriter"/> first and the value second; the reader a
/// static method taking the <see cref="WireReader"/> by reference, and optionally a <c>string field</c> the generator
/// fills with the member's name. A codec whose value parameter is nullable writes its own presence.</remarks>
[AttributeUsage(validOn: (AttributeTargets.Assembly | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter), AllowMultiple = true, Inherited = false)]
public sealed class WireLeafAttribute : Attribute {
    /// <summary>Initializes a new instance of the <see cref="WireLeafAttribute"/> class for a member.</summary>
    /// <param name="codec">The type that declares the writer and the reader.</param>
    /// <param name="write">The writer's name.</param>
    /// <param name="read">The reader's name.</param>
    public WireLeafAttribute(Type codec, string write, string read) {
        Codec = codec;
        Write = write;
        Read = read;
    }
    /// <summary>Initializes a new instance of the <see cref="WireLeafAttribute"/> class for an assembly.</summary>
    /// <param name="type">The type whose form this declares.</param>
    /// <param name="codec">The type that declares the writer and the reader.</param>
    /// <param name="write">The writer's name.</param>
    /// <param name="read">The reader's name.</param>
    public WireLeafAttribute(Type type, Type codec, string write, string read) : this(codec: codec, read: read, write: write) => Type = type;

    /// <summary>Gets the type whose form an assembly-level declaration states, or <see langword="null"/> on a member.</summary>
    public Type? Type { get; }
    /// <summary>Gets the type that declares the writer, and the reader unless <see cref="ReadCodec"/> names another.</summary>
    public Type Codec { get; }
    /// <summary>Gets the type that declares the reader when it is not <see cref="Codec"/>.</summary>
    public Type? ReadCodec { get; init; }
    /// <summary>Gets the writer's name.</summary>
    public string Write { get; }
    /// <summary>Gets the reader's name.</summary>
    public string Read { get; }
}
/// <summary>Declares that a positional record of another assembly, which cannot carry <see cref="WireRecordAttribute"/>
/// here, is sent as a nested record of its primary constructor's members, in their order.</summary>
/// <param name="type">The positional record type.</param>
[AttributeUsage(validOn: AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
public sealed class WireShapeAttribute(Type type) : Attribute {
    /// <summary>Gets the positional record type.</summary>
    public Type Type { get; } = type;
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
/// <summary>What generated record codecs share: content comparisons a delta mask is computed with, and the size of a
/// hand-written leaf, measured by writing it.</summary>
public static class WireRecordSupport {
    [ThreadStatic]
    private static WireWriter? Scratch;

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
    /// <summary>Returns the bytes a hand-written codec writes for a value, by writing it into a scratch writer owned by
    /// the calling thread.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="write">The codec's writer.</param>
    /// <returns>The byte count.</returns>
    public static int Measure<T>(T value, Action<WireWriter, T> write) {
        ArgumentNullException.ThrowIfNull(argument: write);

        var scratch = (Scratch ??= new WireWriter());

        scratch.Reset();
        write(scratch, value);
        return scratch.Length;
    }
    /// <summary>Returns the bytes a UTF-8 string takes behind its 16-bit length.</summary>
    /// <param name="value">The string; <see langword="null"/> takes what an empty string takes.</param>
    /// <returns>The byte count.</returns>
    public static int StringSize(string? value) => (sizeof(ushort) + System.Text.Encoding.UTF8.GetByteCount(s: (value ?? string.Empty)));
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
        if ((value is not null) && (System.Text.Encoding.UTF8.GetByteCount(s: value) > maximum)) {
            throw new InvalidOperationException(message: $"{field} encodes to more than its {maximum}-byte cap");
        }
    }
    /// <summary>Throws for a value its member's predicate refuses: the reader would refuse it, so writing it is a defect.</summary>
    /// <param name="field">The member's name.</param>
    /// <param name="admitted">Whether the predicate admits the value.</param>
    /// <exception cref="InvalidOperationException"><paramref name="admitted"/> is <see langword="false"/>.</exception>
    public static void RequireAdmitted(string field, bool admitted) {
        if (!admitted) {
            throw new InvalidOperationException(message: $"{field} holds a value its wire check refuses");
        }
    }
    /// <summary>Throws for a value no member of its enum names: the reader would refuse it, so writing it is a defect.</summary>
    /// <param name="field">The member's name.</param>
    /// <param name="declared">Whether the value is declared.</param>
    /// <exception cref="InvalidOperationException"><paramref name="declared"/> is <see langword="false"/>.</exception>
    public static void RequireDeclared(string field, bool declared) {
        if (!declared) {
            throw new InvalidOperationException(message: $"{field} holds an enum value its type does not declare");
        }
    }
}
