using Puck.Abstractions.Memory;

namespace Puck.SignedDistance;

// A look value (a colour, a material's roughness, a shade program's parameter) changes a program's appearance and leaves
// its field as it was, and the field derivation (validation, the Lipschitz and bounds analyses, the rigid plan, the part
// programs, the packing) is nearly all of a build. Of hands a rebuild the program it replaces, and when the field
// constructor would read the same inputs the new program shares that program's field derivation, its field's words
// included, and packs only its own appearance section (WithAppearance), or is that program itself when the appearance is
// the same too.
//
// A derivation is named by the instruction array its constructor snapshotted and patched, which only a program sharing
// it (a MemberwiseClone in WithAppearance) holds.
//
// Invariant: a program shares another's field derivation only when every input of the field constructor is equal to
// the one that derivation read. Enforced by Of, the one door to the private constructor, whose every input comes from
// one admitted graph (SdfFieldGraph): it compares the graph's root, which keys every value the constructor reads, and by
// identity the objects a key names by place (a sampled field, a height field), so it may miss a reuse but never grants one
// the constructor would derive differently. A new constructor input is a new field of the graph and of its root.
public sealed partial class SdfProgram {
    /// <summary>Gets the key of the field this program was derived from (<see cref="SdfFieldGraph.Root"/>): equal keys name
    /// one canonical field, however it was spelled.</summary>
    public UInt128 FieldKey { get; private set; }
    /// <summary>Gets the keys of the program's parts (<see cref="SdfFieldGraph.PartKeys"/>): each instruction's, by index,
    /// then each instance's content, by instance. Empty for a program built otherwise than from a field graph.</summary>
    public IReadOnlyList<UInt128> PartKeys { get; private set; } = [];

    /// <summary>Returns an instance's packed bound radius: the radius about its centre that holds its solid, its soft-blend
    /// halo and any scoped field's outward reach, float-safety padded; <see cref="UnmaskableBoundRadius"/> for an
    /// instance whose influence no finite bound holds, and a negative radius for a parked instance.</summary>
    /// <param name="index">The instance's index in <see cref="Instances"/>.</param>
    /// <returns>The radius, in world units.</returns>
    internal float InstanceBoundRadius(int index) => m_instanceRadii[index];

    /// <summary>Gets what admitting this program's field did (<see cref="SdfFieldGraph.Counts"/>).</summary>
    public SdfFieldGraphCounts Admission { get; private set; }

    /// <summary>Returns whether another program shares this program's field derivation: one derived it and the other took
    /// it with a new appearance (<see cref="Of"/>), so their instructions, instances, tables and packed field words are the
    /// same and only the appearance section and the materials differ. A consumer whose product reads the field alone (a
    /// baked mesh, a bake plan, a slot layout) keeps that product across such a program.</summary>
    /// <param name="other">The other program, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="other"/> is this program or shares its field.</returns>
    public bool SharesField(SdfProgram? other) => ((other is not null) && ReferenceEquals(objA: m_storage, objB: other.m_storage));

    // Whether the field constructor, handed a graph's schedule, would read exactly what this program's derivation read:
    // the graph's root names every value it reads, and what a key names by place (a sampled field, a height field's
    // displacement) is compared by identity.
    // A program packed at a composition's seats shares only a derivation packed at the same field seats; one packed at its
    // own counts, only one packed so too (a field of the same key holds world instructions in both or in neither).
    private bool FieldInputsMatch(SdfFieldGraph field, SdfAppearanceOutline appearance, SdfProgramPlacement? placement) {
        if ((m_appearance is null) || (field.Root != FieldKey) || !appearance.Matches(other: m_outline) ||
            (field.SampledBindings.Count != m_sampledBindings.Length) || (field.Instances.Count != m_instances.Length)) {
            return false;
        }
        var seated = ((WorldInstructionCount == 0) ? placement : null);

        if ((m_placement is null) ? (seated is not null) : !m_placement.SeatsFieldAs(other: seated)) { return false; }
        for (var index = 0; (index < m_sampledBindings.Length); index++) {
            if (!ReferenceEquals(objA: field.SampledBindings[index].Field, objB: m_sampledBindings[index].Field)) { return false; }
        }
        for (var index = 0; (index < m_instances.Length); index++) {
            if (!ReferenceEquals(objA: field.Instances[index].Displacement, objB: m_instances[index].Displacement)) { return false; }
        }
        return true;
    }
    // Returns a program sharing this one's field derivation and field words with another appearance of the same outline,
    // whose appearance section packs lazily on first GPU read. The copy holds its first claim and a claim of its own on
    // the field's storage; the caller holds a claim on this program throughout.
    // The copy packs its appearance at the placement it was linked at, whose field seats are this program's
    // (FieldInputsMatch).
    private SdfProgram WithAppearance(SdfAppearance appearance, SdfProgramPlacement? placement) {
        var program = ((SdfProgram)MemberwiseClone());

        program.m_claims = new ClaimCount(claims: 1);
        program.m_packedAppearance = null;
        program.m_appearanceLock = null;
        m_storage.Acquire();
        program.m_appearance = appearance;
        if (m_placement is not null) {
            program.m_placement = placement;
            program.m_appearanceWordCount = AppearanceWordsOf(outline: m_outline, placement: placement);
        }
        program.MeasureAppearance();

        return program;
    }
    // Whether a placement seats this program's appearance where it is packed: both pack at their own counts, or at the
    // same appearance seats.
    private bool SeatsAppearanceAs(SdfProgramPlacement? placement) {
        var seated = ((WorldInstructionCount == 0) ? placement : null);

        return ((m_placement is null) ? (seated is null) : m_placement.SeatsAppearanceAs(other: seated));
    }
    // Whether an appearance is this program's own in every material and screen surface, so the program packs it already.
    private bool HasAppearance(SdfAppearance appearance) =>
        ((m_appearance is { } own) && own.Materials.SequenceEqual(second: appearance.Materials) && own.ScreenSurfaces.SequenceEqual(second: appearance.ScreenSurfaces) && own.EmitterFaces.SequenceEqual(second: appearance.EmitterFaces));
}
