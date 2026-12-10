using System.Collections.Concurrent;
using Puck.World.Authoring;

namespace Puck.World;

public sealed partial record WorldPrototype {
    // A composed row's identity and the rows it was composed from, set only by Compose and cleared by Document's init; and
    // its field's identity, derived on first read.
    private string? m_composedKey;
    private WorldPrototype[]? m_composedFrom;
    private string? m_fieldKey;

    /// <summary>Gets the identity of what the row's field draws (its shapes, drivers, volumes, frames, and which slots are
    /// glass or erode), whatever colours its surfaces: two rows of one field key differ only in their palette's colours,
    /// paints and shading, so a body wearing one restyles in place to wear the other. It is the key of the base's
    /// <see cref="Hash"/> (an uncomposed row's own) and the hash of each attachment that adds to the field
    /// (<see cref="AddsToField"/>), in choice order, so a base and its compositions with attachments that only colour it
    /// share one.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string FieldKey => (m_fieldKey ??= FieldKeyOf(row: this));

    // A row's field identity: the key of its base's hash (its own, uncomposed) and each attachment's that adds to the
    // field, so a base and its compositions with attachments that only colour it share one.
    private static string FieldKeyOf(WorldPrototype row) {
        var inputs = (row.m_composedFrom ?? [row]);
        var builder = new Puck.Maths.IdentityKeyBuilder();

        builder.AppendFramed(text: inputs[0].Hash);
        for (var index = 1; (index < inputs.Length); index++) {
            if (AddsToField(attachment: inputs[index].Document, basis: inputs[0].Document)) { builder.AppendFramed(text: inputs[index].Hash); }
        }

        return $"field:{builder.Hex()}";
    }
    /// <summary>Returns whether an attachment adds to its base's field: it carries shapes, drivers, volumes or frames, or
    /// defines a palette slot whose glass or weathering differs from the base's own, which changes what the field emits
    /// or bakes. One that does none of these (named colours, paints, or a slot's colour and shading alone) only colours
    /// it.</summary>
    /// <param name="attachment">The attachment's document.</param>
    /// <param name="basis">The base's document.</param>
    /// <returns><see langword="true"/> when the attachment adds to the field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="attachment"/> or <paramref name="basis"/> is
    /// <see langword="null"/>.</exception>
    public static bool AddsToField(CreationDocument attachment, CreationDocument basis) {
        ArgumentNullException.ThrowIfNull(argument: attachment);
        ArgumentNullException.ThrowIfNull(argument: basis);

        if ((attachment.Shapes is { Count: > 0 }) || (attachment.Drivers is { Count: > 0 }) || (attachment.Volumes is { Count: > 0 }) || (attachment.Frames is { Count: > 0 })) {
            return true;
        }

        var palette = (basis.Palette ?? []);

        foreach (var entry in (attachment.PaletteAttach ?? [])) {
            if ((entry?.Define is not { } define) || (((uint)entry.Slot) >= ((uint)palette.Count))) { continue; }
            if (!Equals(objA: define.Glass, objB: palette[entry.Slot]?.Glass) || !Equals(objA: define.Weathering, objB: palette[entry.Slot]?.Weathering)) { return true; }
        }

        return false;
    }

    // Whether a row's rig and composition may be shared by every row of its content: the row's shade programs are held
    // and its document holds no state reference (SharedRig says why each excludes it). Once per row.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPrototype, bool[]> Sharing = new();
    // Compositions every holder of equal inputs shares, by composed identity, held weakly: a composition no stamp, rig or
    // pending request holds any more goes with its last holder, so the table never grows with the combinations once seen.
    private static readonly Puck.Abstractions.CodeDerivedSharedValues<string, WorldPrototype> SharedCompositions = new();
    // Compositions over a base whose inputs hold state (or wait for their shade programs), held against that base row,
    // which belongs to one owner: they live as long as it does, and are bounded by the combinations its looks name.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPrototype, ConcurrentDictionary<string, WorldPrototype>> OwnedCompositions = new();

    /// <summary>Gets the rows a composed row was composed from (<see cref="Compose"/>): its base first, then each
    /// attachment in choice order; <see langword="null"/> for a row of the document. A reader that resolves what a row's
    /// owner carries (the templates a body's state reads) reads them through these rows.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<WorldPrototype>? ComposedFrom => m_composedFrom;

    /// <summary>Gets whether the row's rig, and a composition over it, is shared by every row of its content: its shade
    /// programs are held and its document holds no state reference, so nothing derived from it reads one owner's live
    /// state. A row that holds state derives on the thread that owns that state.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SharesDerivations => Shares(row: this);

    private static bool Shares(WorldPrototype row) => Sharing.GetValue(key: row, derive: static row => [(row.m_composedFrom is { } inputs)
        ? inputs.All(predicate: Shares)
        : (ShadeReference.HoldsEvery(palette: row.Document.Palette) &&
            (row.Document.PaletteAttach ?? []).All(predicate: static entry => ShadeReference.HoldsEvery(palette: (entry?.Define is { } define) ? [define] : null)) &&
            !WorldStateDocumentValues.HasReference(graph: row.Document))])[0];

    /// <summary>Returns the creation a base row wears with attachments attached, in choice order
    /// (<see cref="CreationAttachments.Compose"/>): a row carrying the base's id and facets and the composed document,
    /// whose <see cref="Hash"/> is its composed identity, derived from the base's hash and each attachment's in order,
    /// and whose <see cref="Rig"/> every holder of the same identity shares. A derived product, never the truth: a
    /// composition is cached by that identity process-wide and held weakly, or, where an input holds state, held
    /// against the base row; a miss composes again.</summary>
    /// <remarks>Composes, and on the rig's first read compiles, on the calling thread; a frame thread hands both to a
    /// worker.</remarks>
    /// <param name="basis">The base row.</param>
    /// <param name="attachments">The attachment rows in choice order, each an attachment of <paramref name="basis"/>; a
    /// <see langword="null"/> entry attaches nothing for its choice.</param>
    /// <returns><paramref name="basis"/> itself when nothing attaches, else the composed row.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="basis"/> is <see langword="null"/>.</exception>
    /// <exception cref="Puck.Assets.Documents.DocumentValidationException">An input's document fails the canonicalizer's
    /// validation, so it has no hash to compose under.</exception>
    public static WorldPrototype Compose(WorldPrototype basis, ReadOnlySpan<WorldPrototype?> attachments) {
        ArgumentNullException.ThrowIfNull(argument: basis);

        var any = false;
        var shares = Shares(row: basis);

        foreach (var attachment in attachments) {
            if (attachment is null) { continue; }
            any = true;
            shares &= Shares(row: attachment);
        }
        if (!any) { return basis; }

        var key = ComposedKey(basis: basis, attachments: attachments);
        var inputs = (Basis: basis, Attachments: attachments.ToArray(), Key: key);

        return (shares
            ? SharedCompositions.GetValue(derive: static inputs => Build(attachments: inputs.Attachments, basis: inputs.Basis, key: inputs.Key), key: key, state: inputs)
            : OwnedCompositions.GetValue(key: basis, derive: static _ => new(comparer: StringComparer.Ordinal))
                .GetOrAdd(key: key, valueFactory: static (key, inputs) => Build(attachments: inputs.Attachments, basis: inputs.Basis, key: key), factoryArgument: inputs));
    }
    /// <summary>Returns the composed identity of a base row with attachments: <c>composed:</c> and the 128-bit key of
    /// the base's hash and each attachment's hash, in choice order, an absent attachment as an empty part.</summary>
    /// <param name="basis">The base row.</param>
    /// <param name="attachments">The attachment rows in choice order.</param>
    /// <returns>The identity.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="basis"/> is <see langword="null"/>.</exception>
    public static string ComposedKey(WorldPrototype basis, ReadOnlySpan<WorldPrototype?> attachments) {
        ArgumentNullException.ThrowIfNull(argument: basis);

        var builder = new Puck.Maths.IdentityKeyBuilder();

        builder.AppendFramed(text: basis.Hash);
        foreach (var attachment in attachments) { builder.AppendFramed(text: (attachment?.Hash ?? string.Empty)); }

        return $"composed:{builder.Hex()}";
    }
    private static WorldPrototype Build(WorldPrototype basis, WorldPrototype?[] attachments, string key) {
        var documents = new CreationDocument?[attachments.Length];

        for (var index = 0; (index < attachments.Length); index++) { documents[index] = attachments[index]?.Document; }

        var row = (basis with {
            Document = CreationAttachments.Compose(attachments: documents, basis: basis.Document),
            HashRaw = key,
            AttachesTo = null,
        });

        row.m_composedKey = key;
        row.m_composedFrom = [basis, .. attachments.OfType<WorldPrototype>()];

        return row;
    }
}
