using System.Numerics;
using System.Runtime.InteropServices;

namespace Puck.SignedDistance;

public sealed partial class SdfProgramBuilder {
    // The material id and the instance ordinal this builder's first material and first instance take: zero for a builder
    // that emits a whole program, a segment's seats while it emits one (BeginSegment). Every id the builder hands out or
    // checks is absolute, so a segment's emitter records the ids the linked program will carry.
    private int m_materialBase;
    private int m_instanceBase;

    // The seats a composition's segments were linked at (SdfProgramSegments.Composition.Link), which the program packs
    // their words at; null for a builder that links no composition, which packs at the program's own counts.
    private SdfProgramPlacement? m_placement;

    private int MaterialEnd => (m_materialBase + m_materials.Count);

    // Names the seats the segments linked so far stand at, for the program Build makes.
    internal void Place(SdfProgramPlacement? placement) => m_placement = placement;

    /// <summary>A retained segment of a program: everything one emission declared (instructions, instances, materials,
    /// screens, side tables), at the material ids and instance ordinals it was emitted at
    /// (<see cref="BeginSegment"/>). It is immutable and holds no reference to the builder that emitted it, so any
    /// builder links it, on any thread, into any number of programs (<see cref="AppendSegment"/>).</summary>
    public sealed class Segment {
        private (int First, int End)[]? m_slots;

        internal Segment() { }

        // The dynamic-transform slots the segment reads, by its dynamic instances and its TransformDynamic instructions,
        // as ascending half-open ranges; found on first use, which the build worker makes.
        internal (int First, int End)[] Slots {
            get {
                if (m_slots is { } known) { return known; }

                var slots = new List<(int First, int End)>();

                foreach (var instance in Instances) {
                    if (instance.IsDynamic) { slots.Add(item: (instance.Slot, (instance.Slot + 1))); }
                }
                foreach (var instruction in Instructions) {
                    if (instruction.Op == SdfOp.TransformDynamic) {
                        var slot = ((int)instruction.Data0.X);

                        slots.Add(item: (slot, (slot + 1)));
                    }
                }
                return (m_slots = SdfProgramChanges.Coalesce(ranges: slots));
            }
        }

        // Whether the segment holds instructions outside its instances (the world's, which one group of the linked program
        // bakes), found on first use, which the build worker makes. Read from the instructions as emitted, so it can only
        // say more than the linked program holds: admission removes instructions and adds none.
        private int m_holdsWorld = -1;

        internal bool HoldsWorld {
            get {
                if (m_holdsWorld >= 0) { return (m_holdsWorld != 0); }

                var owned = 0;

                foreach (var instance in Instances) { owned += (instance.End - instance.First); }
                m_holdsWorld = ((owned < Instructions.Length) ? 1 : 0);
                return (m_holdsWorld != 0);
            }
        }

        // What the segment takes of each lane a composition seats it in beside its instance ordinals and material ids
        // (SdfProgramSegments): at most this many directory segments and field heap vectors in any program that links it
        // (SdfProgram.SegmentStartsOf, HeapVectorBoundOf), and exactly this many appearance vectors after its material
        // rows (SdfAppearance.TailVectorsOf).
        internal int DirectoryRows { get; init; }
        internal int HeapVectors { get; init; }
        internal int AppearanceVectors { get; init; }

        internal SdfSweepCurve[] Curves { get; init; } = [];
        internal SdfScreenSurface[] EmitterFaces { get; init; } = [];
        internal Puck.Assets.AssetContentHash GlyphAtlas { get; init; }
        internal float GlyphStroke { get; init; } = float.PositiveInfinity;
        internal SdfInstanceRange[] Instances { get; init; } = [];
        internal SdfInstruction[] Instructions { get; init; } = [];
        internal SdfMaterial[] Materials { get; init; } = [];
        internal SdfCompiledPath[] Paths { get; init; } = [];
        internal (int InstructionIndex, Vector2[] Vertices)[] Polygons { get; init; } = [];
        internal int ReservedPathWords { get; init; }
        internal SdfSampledBinding[] Samples { get; init; } = [];
        // The closed material scopes the segment's recolor windows name, each by its place here.
        internal (int Base, int End)[] Scopes { get; init; } = [];
        internal SdfScreenSurface[] Screens { get; init; } = [];
        internal int Shapes { get; init; }
        // The bake unions the segment opened, which its instances name from zero (SdfInstanceRange.BakeUnion).
        internal int BakeUnions { get; init; }
        // Scope is the window's place in Scopes, or negative for a window emitted in no scope.
        internal (SdfOp Op, int Material, long MaxDelta, int Scope)[] Windows { get; init; } = [];

        /// <summary>Gets the ordinal of the segment's first instance in a program that links it.</summary>
        public int InstanceBase { get; init; }
        /// <summary>Gets the number of instances the segment declares.</summary>
        public int InstanceCount => Instances.Length;
        /// <summary>Gets the number of instructions the segment declares.</summary>
        public int InstructionCount => Instructions.Length;
        /// <summary>Gets the id of the segment's first material in a program that links it.</summary>
        public int MaterialBase { get; init; }
        /// <summary>Gets the number of materials the segment registers.</summary>
        public int MaterialCount => Materials.Length;
    }

    /// <summary>Starts a segment in the owned storage, as <see cref="Clear"/> starts a program: every material it
    /// registers takes an id from <paramref name="materialBase"/> up and every instance an ordinal from
    /// <paramref name="instanceBase"/> up, the ids the program that links the segment carries, so what the emitter
    /// records while emitting names the linked program's rows.</summary>
    /// <param name="materialBase">The id the segment's first material takes.</param>
    /// <param name="instanceBase">The ordinal the segment's first instance takes.</param>
    /// <exception cref="ArgumentOutOfRangeException">A base is negative.</exception>
    public void BeginSegment(int materialBase, int instanceBase) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: materialBase);
        ArgumentOutOfRangeException.ThrowIfNegative(value: instanceBase);
        Clear();
        m_materialBase = materialBase;
        m_instanceBase = instanceBase;
    }
    /// <summary>Retains everything emitted since <see cref="BeginSegment"/> as a segment and leaves the builder as
    /// <see cref="Clear"/> does.</summary>
    /// <returns>The segment.</returns>
    /// <exception cref="InvalidOperationException">An instance, an object, a bake union, a field scope or a material scope
    /// is still open.</exception>
    public Segment EndSegment() {
        RequireEmissionBoundary();
        if ((m_objectInstances >= 0) || (m_materialScopes.Count > 0)) {
            throw new InvalidOperationException(message: "A segment must end with every object and material scope it opened closed.");
        }
        var windows = new (SdfOp Op, int Material, long MaxDelta, int Scope)[m_materialRecolorWindows.Count];
        List<SdfMaterialScope>? scopes = null;

        for (var index = 0; (index < windows.Length); index++) {
            var window = m_materialRecolorWindows[index];
            var scope = -1;

            if (window.Scope is { } owner) {
                scopes ??= [];
                scope = scopes.IndexOf(item: owner);
                if (scope < 0) {
                    scope = scopes.Count;
                    scopes.Add(item: owner);
                }
            }
            windows[index] = (window.Op, window.Material, window.MaxDelta, scope);
        }
        var closed = ((scopes is null) ? [] : new (int Base, int End)[scopes.Count]);

        for (var index = 0; (index < closed.Length); index++) { closed[index] = (scopes![index].MaterialBase, scopes[index].MaterialEnd!.Value); }
        var instructions = CollectionsMarshal.AsSpan(list: m_instructions);
        var segment = new Segment {
            AppearanceVectors = SdfAppearance.TailVectorsOf(materials: m_materials),
            BakeUnions = m_bakeUnions,
            DirectoryRows = SdfProgram.SegmentStartsOf(instances: CollectionsMarshal.AsSpan(list: m_instances), instructions: instructions),
            HeapVectors = SdfProgram.HeapVectorBoundOf(curves: CollectionsMarshal.AsSpan(list: m_sweepCurves), instructions: instructions, paths: CollectionsMarshal.AsSpan(list: m_paths), polygons: CollectionsMarshal.AsSpan(list: m_convexPolygonProfiles)),
            Curves = [.. m_sweepCurves],
            EmitterFaces = [.. m_emitterFaces],
            GlyphAtlas = m_glyphAtlas,
            GlyphStroke = m_glyphStroke,
            InstanceBase = m_instanceBase,
            Instances = [.. m_instances],
            Instructions = [.. m_instructions],
            MaterialBase = m_materialBase,
            Materials = [.. m_materials],
            Paths = [.. m_paths],
            Polygons = [.. m_convexPolygonProfiles],
            ReservedPathWords = m_reservedPathWords,
            Samples = [.. m_sampledBindings],
            Scopes = closed,
            Screens = [.. m_screenSurfaces],
            Shapes = m_shapeCount,
            Windows = windows,
        };

        Clear();
        return segment;
    }
    /// <summary>Links a segment into the program this builder composes, at the seats it was emitted at: its materials at
    /// <see cref="Segment.MaterialBase"/> and its instances at <see cref="Segment.InstanceBase"/>, relocating only its
    /// instruction indices and bake unions. The ordinals between the instances linked so far and the segment's first are
    /// filled with vacant instances (inactive, with no instructions), and the material ids no segment registers hold
    /// default materials no shape names, so a segment coming or going moves no other segment's ids. Link segments in
    /// ascending order of <see cref="Segment.InstanceBase"/> into a builder that composes nothing else.</summary>
    /// <param name="segment">The segment.</param>
    /// <exception cref="ArgumentNullException"><paramref name="segment"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">An instance, a bake union or a scope is open, this builder is emitting
    /// a segment of its own, or the segment's instances begin below the ordinals already linked.</exception>
    /// <exception cref="ArgumentException">The segment declares a screen index already declared.</exception>
    /// <exception cref="SdfProgramCapacityException">The linked program would pass <see cref="MaxInstances"/> or the
    /// material ceiling.</exception>
    public void AppendSegment(Segment segment) {
        ArgumentNullException.ThrowIfNull(argument: segment);
        RequireEmissionBoundary();
        if ((m_materialBase != 0) || (m_instanceBase != 0) || (m_materialScopes.Count > 0) || (m_objectInstances >= 0)) {
            throw new InvalidOperationException(message: "A segment links into a builder that is emitting no segment, object or material scope of its own.");
        }
        // A segment of no instances holds no ordinal, so where it stands among the instances is only its link order.
        if ((segment.Instances.Length > 0) && (segment.InstanceBase < m_instances.Count)) {
            throw new InvalidOperationException(message: $"A segment whose instances begin at ordinal {segment.InstanceBase} was linked after {m_instances.Count} instances: link segments in ascending order of their first instance.");
        }
        if ((segment.InstanceBase + segment.Instances.Length) > MaxInstances) {
            throw new SdfProgramCapacityException(capacity: "instances", limit: MaxInstances, message: $"A program may declare at most {MaxInstances} instances.");
        }
        if ((segment.MaterialBase + segment.Materials.Length) > ScreenMaterialId) {
            throw new SdfProgramCapacityException(capacity: "materials", limit: ScreenMaterialId, message: $"A program's composed material palette may declare at most {ScreenMaterialId} materials.");
        }
        var offset = m_instructions.Count;

        m_placement = null;
        while ((segment.Instances.Length > 0) && (m_instances.Count < segment.InstanceBase)) {
            m_instances.Add(item: new SdfInstanceRange(First: offset, End: offset, IsDynamic: false, Center: Vector3.Zero, Radius: 0f, Slot: 0, Active: false));
        }
        LinkMaterials(segment: segment);
        if (segment.GlyphAtlas != default) { SampleGlyphAtlas(atlas: segment.GlyphAtlas); }
        m_glyphStroke = MathF.Min(x: m_glyphStroke, y: segment.GlyphStroke);
        m_instructions.AddRange(collection: segment.Instructions);
        foreach (var instance in segment.Instances) {
            m_instances.Add(item: instance with {
                BakeUnion = ((instance.BakeUnion < 0) ? -1 : (instance.BakeUnion + m_bakeUnions)),
                End = (instance.End + offset),
                First = (instance.First + offset),
            });
        }
        m_bakeUnions += segment.BakeUnions;
        foreach (var polygon in segment.Polygons) { m_convexPolygonProfiles.Add(item: ((polygon.InstructionIndex + offset), polygon.Vertices)); }
        foreach (var path in segment.Paths) { m_paths.Add(item: ((offset == 0) ? path : path with { InstructionIndex = (path.InstructionIndex + offset) })); }
        foreach (var curve in segment.Curves) { m_sweepCurves.Add(item: curve with { InstructionIndex = (curve.InstructionIndex + offset) }); }
        foreach (var sample in segment.Samples) { m_sampledBindings.Add(item: sample with { InstructionIndex = (sample.InstructionIndex + offset) }); }
        // An emitter face is numbered by its place among the program's faces; its instance is an ordinal the seat fixed.
        foreach (var face in segment.EmitterFaces) { m_emitterFaces.Add(item: face with { ScreenIndex = m_emitterFaces.Count }); }
        foreach (var screen in segment.Screens) {
            if (!m_screenIndices.Add(item: screen.ScreenIndex)) {
                throw new ArgumentException(paramName: nameof(segment), message: $"Screen index {screen.ScreenIndex} is already declared; the screen tables are keyed by index.");
            }
            m_screenSurfaces.Add(item: screen);
        }
        if (segment.Windows.Length > 0) {
            var scopes = ((segment.Scopes.Length == 0) ? [] : new SdfMaterialScope[segment.Scopes.Length]);

            for (var index = 0; (index < scopes.Length); index++) {
                scopes[index] = new SdfMaterialScope(builder: this, materialBase: segment.Scopes[index].Base, materialEnd: segment.Scopes[index].End);
            }
            foreach (var window in segment.Windows) {
                m_materialRecolorWindows.Add(item: (window.Op, window.Material, window.MaxDelta, ((window.Scope >= 0) ? scopes[window.Scope] : null)));
            }
        }
        m_reservedPathWords = checked((m_reservedPathWords + segment.ReservedPathWords));
        m_shapeCount += segment.Shapes;
        // Each segment was emitted from a cleared builder, so no fold or recolor of one reaches the next.
        m_materialRecolor = null;
        m_positionalFold = null;
    }
    // Places a segment's materials at its base, filling ids below it that nothing registered with default materials.
    private void LinkMaterials(Segment segment) {
        var materials = segment.Materials;

        if (materials.Length == 0) { return; }
        var end = (segment.MaterialBase + materials.Length);
        var held = m_materials.Count;

        if (held < end) {
            m_materials.EnsureCapacity(capacity: end);
            CollectionsMarshal.SetCount(list: m_materials, count: end);
            // SetCount exposes whatever the storage held; every id below the segment's that nothing registered is vacant.
            if (held < segment.MaterialBase) { CollectionsMarshal.AsSpan(list: m_materials)[held..segment.MaterialBase].Fill(value: VacantMaterial); }
        }
        materials.CopyTo(destination: CollectionsMarshal.AsSpan(list: m_materials)[segment.MaterialBase..]);
    }
    // The material a linked program holds at an id no segment registered: admissible, and named by no shape.
    private static readonly SdfMaterial VacantMaterial = new(Albedo: Vector3.Zero);
}
