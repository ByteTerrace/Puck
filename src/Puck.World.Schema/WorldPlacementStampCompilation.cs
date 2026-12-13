using System.Numerics;
using Puck.Abstractions;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.World.Authoring;

namespace Puck.World;

/// <summary>The immutable canonical occurrences of a placement. Both graphics and contact consume these exact
/// fixed-point origins, including surface admission. Candidate ordinals survive dropped occurrences.</summary>
public sealed class CompiledPlacementStamp {
    private readonly FixedCreationStampInstance[] m_instances;
    private readonly int[]? m_ordinals;

    internal CompiledPlacementStamp(CompiledPlacementFrame frame, FixedQuaternion rotation,
        FixedCreationStampInstance[] instances, int[]? ordinals = null) {
        Frame = frame; FixedRotation = rotation; Rotation = rotation.ToQuaternion();
        m_instances = instances; m_ordinals = ordinals;
    }

    /// <summary>The undistributed root's resolved frame, or the authored distribution/mirror group frame.</summary>
    public CompiledPlacementFrame Frame { get; }
    /// <summary>The canonical fixed-point orientation.</summary>
    public FixedQuaternion FixedRotation { get; }
    /// <summary>The presentation widening of the canonical orientation.</summary>
    public Quaternion Rotation { get; }
    /// <summary>The number of accepted occurrences, including reflections.</summary>
    public int Count => m_instances.Length;
    /// <summary>The read-only fixed-world instances.</summary>
    public ReadOnlySpan<FixedCreationStampInstance> Instances => m_instances;
    /// <summary>Expresses the resolved occurrences in a containing placement's coordinates, retaining their identities.</summary>
    public CompiledPlacementStamp RelativeTo(CompiledPlacementFrame parent) {
        var inverse = parent.FixedRotation.Conjugate();
        var instances = new FixedCreationStampInstance[Count];
        for (var index = 0; index < Count; index++) {
            var instance = m_instances[index];
            instances[index] = new(parent.ToLocal(instance.Origin), instance.ReflectionNormal is { } normal ? inverse.Rotate(normal) : null);
        }
        return new(Frame.RelativeTo(parent: parent), inverse * FixedRotation, instances, m_ordinals);
    }
    /// <summary>The original candidate identity of an accepted occurrence.</summary>
    public int OccurrenceAt(int index) => m_ordinals is null ? index : m_ordinals[index];
    /// <summary>Visits the same canonical origins contact consumes, widened once at the presentation boundary.</summary>
    public void ForEach<TVisitor>(ref TVisitor visitor) where TVisitor : struct, ICreationStampVisitor {
        foreach (var instance in m_instances) {
            visitor.Visit(new CreationStampInstance(instance.Origin.ToVector3(), instance.ReflectionNormal?.ToVector3()));
        }
    }
    /// <summary>Visits fixed-world instances without a separate expansion or surface query.</summary>
    public void ForEachFixed(Action<FixedCreationStampInstance> visitor) {
        foreach (var instance in m_instances) { visitor(instance); }
    }
}
public static partial class WorldPlacementStamp {
    private sealed class StampEntry {
        public object Gate { get; } = new();

        public CompiledPlacementFrame Frame;
        public ulong Seed;

        public GroundInput[] Inputs = [];

        public CompiledPlacementStamp? Stamp;
    }
    private sealed class ContextEntry {
        public object Gate { get; } = new();

        public IReadOnlyList<WorldPrototype>? Creations;
        public ulong Seed;
        public CompilationContext? Context;
        // The bound values a live section's frames read when Context was made (WorldPlacementFrameCompilation.ReadLive).
        public WorldPlacementFrameCompilation.LiveReading[]? Live;
    }
    private readonly record struct GroundInput(CreationDocument Document, CompiledPlacementStamp Stamp, FixedQ4816 Scale, float Margin) {
        public bool Same(in GroundInput other) => ReferenceEquals(Document, other.Document) &&
            ReferenceEquals(Stamp, other.Stamp) && Scale == other.Scale && Margin == other.Margin;
    }
    private sealed class FieldEntry {
        public GroundInput[] Inputs = [];
        public SdfFieldEvaluator? Field;
    }

    private static readonly WorldPlacementsSection EmptySection = new();
    private static readonly CodeDerivedTable<WorldPlacement, StampEntry> Stamps = new();
    private static readonly CodeDerivedTable<WorldPlacementsSection, ContextEntry> Contexts = new();

    private static bool SameInputs(GroundInput[] a, GroundInput[] b) {
        if (a.Length != b.Length) { return false; }
        for (var i = 0; i < a.Length; i++) { if (!a[i].Same(b[i])) { return false; } }
        return true;
    }

    // The ground fields built from one first input, most recently read first.
    private sealed class GroundShare {
        public readonly List<FieldEntry> Fields = [];
    }
    // The most fields one first input keeps. The sets of targets that begin with one placement are few; a set whose
    // later targets keep moving would otherwise hold a field for every stamp they ever had.
    private const int MaxSharedGrounds = 8;
    private static readonly CodeDerivedTable<CompiledPlacementStamp, GroundShare> Grounds = new();

    // The contact field of a set of ground inputs: a function of the inputs alone (each target's creation, stamp, scale
    // and margin), so it is held against the first input's stamp for every context whose rows read the same targets at
    // the same stamps. A section that replaces other rows (a deal, a response, a projected row) reads the field its
    // predecessor built, with the regions walks have recorded in it, instead of building and warming it again. An
    // evaluator answers walks from any thread, so two contexts read one freely.
    private static SdfFieldEvaluator SharedGround(GroundInput[] inputs) {
        if (inputs.Length == 0) { return BuildGround(inputs: inputs); }
        var share = Grounds.GetValue(key: inputs[0].Stamp, derive: static _ => new GroundShare());

        lock (share) {
            var fields = share.Fields;

            for (var index = 0; (index < fields.Count); index++) {
                var held = fields[index];

                if (!SameInputs(a: held.Inputs, b: inputs)) { continue; }
                if (index != 0) { fields.RemoveAt(index: index); fields.Insert(index: 0, item: held); }
                return held.Field!;
            }
            var field = BuildGround(inputs: inputs);

            if (fields.Count == MaxSharedGrounds) { fields.RemoveAt(index: (fields.Count - 1)); }
            fields.Insert(index: 0, item: new FieldEntry { Field = field, Inputs = inputs });
            return field;
        }
    }
    private static SdfFieldEvaluator BuildGround(GroundInput[] inputs) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        foreach (var input in inputs) {
            WorldSolidContact.Emit(builder: builder, document: input.Document, stamp: input.Stamp, margin: input.Margin, material: material);
        }
        WorldBootWork.Count(kind: WorldBootWork.SurfaceFields);
        // Regional, recording every region on its way: a projection walks the chains near each copy it lands, and the
        // work it does is a function of the field and the copies alone, as placement compilation needs.
        return new SdfFieldEvaluator(program: builder.Build(), reading: SdfFieldReading.Contact, regional: true, recordsRegions: true);
    }
    // A section's context is kept for its creations and seed. A section with bound translations or lattice steps
    // (WorldPlacementFrameCompilation.HasLiveInputs) keeps it while the values those bindings read stand: the context's
    // frames are a function of the section, the creations, the seed and those values, which ReadLive reads exactly as
    // frame compilation does, so an equal reading answers with the held context and a moved one makes its successor.
    private static CompilationContext ContextFor(WorldDefinition definition, ulong seed, int revision) {
        var section = (definition.PlacementRowsSection ?? EmptySection);
        var entry = Contexts.GetValue(section, static _ => new ContextEntry());

        lock (entry.Gate) {
            var standing = (!WorldPlacementFrameCompilation.HasLiveInputs(section: section) || WorldPlacementFrameCompilation.ReadLive(section: section, held: ref entry.Live));
            var same = ((entry.Context is { } held) && ReferenceEquals(objA: entry.Creations, objB: definition.Creations) && (entry.Seed == seed) && (held.Revision == revision));

            if (same && standing) { return entry.Context!; }
            var context = (same ? entry.Context!.Moved(section: section) : new CompilationContext(section, definition.Creations, seed, revision));

            if (CodeRevision.Current == revision) {
                entry.Creations = definition.Creations; entry.Seed = seed; entry.Context = context;
            }
            return context;
        }
    }
    /// <summary>Gets canonical fixed-point occurrences from immutable placement/creation/seed/code inputs. A warmed
    /// unchanged context answers before descriptor validation, source-array construction or surface queries.</summary>
    public static CompiledPlacementStamp Resolve(WorldDefinition definition, WorldPlacement placement,
        CompiledPlacementFrame? frameOverride = null, ulong? worldSeed = null) {
        var revision = CodeRevision.Current;
        var context = ContextFor(definition, worldSeed ?? definition.Generation?.WorldSeed ?? 0UL, revision);
        lock (context.Gate) { return context.StampOf(placement, frameOverride); }
    }
    /// <summary>Returns the ground a row's surface policy projects onto: the contact field of its targets at their
    /// resolved stamps, compiled once per set of target stamps and shared with the row's own surface projection.</summary>
    /// <param name="definition">The world definition holding the row.</param>
    /// <param name="placement">The row whose <see cref="WorldPlacement.Surface"/> names the targets.</param>
    /// <returns>The ground field, or <see langword="null"/> when the row has no valid surface policy.</returns>
    public static SdfFieldEvaluator? GroundOf(WorldDefinition definition, WorldPlacement placement) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: placement);
        var context = ContextFor(definition, definition.Generation?.WorldSeed ?? 0UL, CodeRevision.Current);

        lock (context.Gate) { return context.GroundOf(row: placement); }
    }
    /// <summary>The indexed canonical frame provider. Only requested projected single roots are resolved; a
    /// distribution, reflection or deal template retains its authored group frame.</summary>
    public static IReadOnlyDictionary<string, CompiledPlacementFrame> ResolveFrames(WorldDefinition definition) =>
        ContextFor(definition, definition.Generation?.WorldSeed ?? 0UL, CodeRevision.Current).FrameTable;

    // One row (declared or an edit in flight), through the same context the indexed provider uses. The dictionary
    // owns row identity checks, avoiding a document scan on every audio, animation or editor frame read.
    internal static CompiledPlacementFrame ResolveFrame(WorldDefinition definition, WorldPlacement row) {
        var context = ContextFor(definition, (definition.Generation?.WorldSeed ?? 0UL), CodeRevision.Current);

        lock (context.Gate) { return context.FrameOf(row: row); }
    }
    /// <summary>Validates and holds one surface descriptor in the immutable indexed context, without projecting.</summary>
    public static bool TryValidateSurface(WorldDefinition definition, WorldPlacement placement, out string reason) {
        if (placement.Surface is null) { reason = string.Empty; return true; }
        var context = ContextFor(definition, definition.Generation?.WorldSeed ?? 0UL, CodeRevision.Current);
        lock (context.Gate) { return context.TryDescriptor(placement, out _, out reason); }
    }
    private static readonly CodeDerivedTable<WorldPlacement, WorldPlacement> FrameSources = new();
    private static WorldPlacement Original(WorldPlacement row) => FrameSources.TryGetValue(row, out var original) ? original : row;

    internal static void CarryAcrossHolding(WorldPlacement before, WorldPlacement after) {
        FrameSources.AddOrUpdate(after, Original(before));
        if (Stamps.TryGetValue(before, out var entry)) { Stamps.AddOrUpdate(after, entry); }
    }
    // A holding-only replacement section keeps the source section's context, rebased onto the replacing rows, so a
    // response selection neither re-validates a surface descriptor nor resolves a frame or stamp again.
    internal static void CarryAcrossHolding(WorldPlacementsSection source, WorldPlacementsSection target, IReadOnlyDictionary<WorldPlacement, WorldPlacement> replaced) {
        if (!Contexts.TryGetValue(source, out var held)) { return; }
        CompilationContext? context;
        IReadOnlyList<WorldPrototype>? creations;
        ulong seed;

        lock (held.Gate) { context = held.Context; creations = held.Creations; seed = held.Seed; }
        if ((context is null) || (context.Revision != CodeRevision.Current)) { return; }

        // A selection outside the projection graph changes no stamp inputs.
        // Its row has the same authored transform as the original, including
        // inherited scale. Keep the context and its sampled live inputs.
        if (Independent()) {
            lock (held.Gate) {
                if (ReferenceEquals(context, held.Context)) {
                    Contexts.AddOrUpdate(target, new ContextEntry {
                        Context = context, Seed = seed, Creations = creations,
                        Live = held.Live is { } live ? [.. live] : null,
                    });
                }
            }
            return;
        }
        var rebased = context.Rebase(replaced: replaced, section: target);
        var entry = Contexts.GetValue(target, static _ => new ContextEntry());

        lock (entry.Gate) {
            if (entry.Context is null) { entry.Creations = creations; entry.Seed = seed; entry.Context = rebased; }
        }

        bool Independent() {
            foreach (var row in replaced.Keys) {
                if (row.Surface is not null) { return false; }
            }
            foreach (var row in source.Rows ?? []) {
                if (row.Surface is not { } surface) { continue; }
                foreach (var changed in replaced.Keys) {
                    if (surface.Targets.Contains(changed.Id, StringComparer.Ordinal)) { return false; }
                }
            }
            return true;
        }
    }
}
