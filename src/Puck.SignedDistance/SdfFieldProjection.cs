using Puck.Abstractions.Memory;
using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>The root mode of an admitted-subtree projection (<see cref="SdfFieldProjection"/>): which shapes stand at
/// the root and whether instance culling applies.</summary>
[Flags]
public enum SdfFieldRootMode {
    /// <summary>Contact/default root mode: detail flags remain on shapes, and instance culling applies when a whole
    /// program is projected without rebinding poses.</summary>
    None = 0,
    /// <summary>Includes detail shapes by clearing <see cref="SdfInstruction.Detail"/> on projected shapes, matching
    /// what the mesh bake and audit kernels evaluate.</summary>
    IncludeDetail = (1 << 0),
    /// <summary>Disables instance culling so readers walk the projected stream directly (chain, segment and region
    /// bounds still apply).</summary>
    Unculled = (1 << 1),
}

// The admitted field surface SdfFieldEvaluator and SdfFieldProjection.ProjectFrom read: implemented by both an admitted
// SdfProgram and a lightweight SdfFieldProjection so CPU compilation and nested projections share one path.
internal interface ISdfFieldSource {
    ulong GlyphAtlas { get; }
    float GlyphStroke { get; }
    IReadOnlyList<SdfInstanceRange> Instances { get; }
    ReadOnlySpan<SdfInstruction> InstructionsSpan { get; }
    bool Primeable { get; }
    ReadOnlyMemory<SdfProgram.RootFrame> RootFrames { get; }
    bool ScopesIntact { get; }
    float StepScale { get; }

    float ShapeStepScaleAt(int instructionIndex);
    IReadOnlyList<SdfReliefMask> ReliefMasksAt(int instructionIndex);
    bool TryConvexPolygonVertices(int instructionIndex, out Vector2[] vertices);
    bool TrySweepCurve(int instructionIndex, out SdfSweepCurve curve);
    bool TryPathEdges(int instructionIndex, out IReadOnlyList<SdfPathEdge> edges);
    bool TrySampledRegion(int handle, out int dimX, out int dimY, out int dimZ, out SdfSampledSnapshot snapshot);
}

/// <summary>
/// An immutable, lightweight projection of an admitted field subtree (<see cref="SdfProgram.Project(IReadOnlyList{int}, SdfFieldRootMode, IReadOnlyDictionary{int, DynamicTransform}?, IReadOnlyDictionary{int, SdfSampledSnapshot}?, IReadOnlySet{int}?)"/>)
/// with explicit root modes and bindings (dynamic slot poses, sampled snapshots, and union-promoted roots).
/// <para>A projection carries only the projected instructions and references to the immutable side-table entries,
/// decoded relief masks, shape step scales and sampled snapshots they name — never the parent <see cref="SdfProgram"/>,
/// packed GPU words, rigid plans or part programs — so a bake group or skin source never pins a whole program or pays
/// for GPU compilation.</para>
/// </summary>
public sealed class SdfFieldProjection : ISdfFieldSource {
    private readonly record struct SampledEntry(int DimX, int DimY, int DimZ, SdfSampledSnapshot Snapshot);

    private readonly ReadOnlyMemory<SdfInstruction> m_instructions;
    private readonly MemoryList<SdfInstruction> m_instructionsView;
    private readonly IReadOnlyList<SdfInstanceRange> m_instances;
    private readonly bool m_primeable;
    private readonly bool m_scopesIntact;
    private readonly (int InstructionIndex, Vector2[] Vertices)[] m_convexPolygonProfiles;
    private readonly SdfSweepCurve[] m_sweepCurves;
    private readonly SdfCompiledPath[] m_paths;
    private readonly (int InstructionIndex, IReadOnlyList<SdfReliefMask> Masks)[] m_reliefMasks;
    private readonly (int InstructionIndex, float Scale)[] m_shapeStepScales;
    private readonly Dictionary<int, SampledEntry>? m_sampled;

    private SdfFieldProjection(
        ReadOnlyMemory<SdfInstruction> instructions,
        SdfFieldRootMode rootMode,
        ulong glyphAtlas,
        float glyphStroke,
        float stepScale,
        IReadOnlyList<SdfInstanceRange> instances,
        bool primeable,
        bool scopesIntact,
        (int InstructionIndex, Vector2[] Vertices)[] convexPolygonProfiles,
        SdfSweepCurve[] sweepCurves,
        SdfCompiledPath[] paths,
        (int InstructionIndex, IReadOnlyList<SdfReliefMask> Masks)[] reliefMasks,
        (int InstructionIndex, float Scale)[] shapeStepScales,
        Dictionary<int, SampledEntry>? sampled
    ) {
        m_instructions = instructions;
        m_instructionsView = new MemoryList<SdfInstruction>(instructions);
        RootMode = rootMode;
        GlyphAtlas = glyphAtlas;
        GlyphStroke = glyphStroke;
        StepScale = stepScale;
        m_instances = instances;
        m_primeable = primeable;
        m_scopesIntact = scopesIntact;
        m_convexPolygonProfiles = convexPolygonProfiles;
        m_sweepCurves = sweepCurves;
        m_paths = paths;
        m_reliefMasks = reliefMasks;
        m_shapeStepScales = shapeStepScales;
        m_sampled = sampled;
    }

    /// <summary>Gets the projected instructions in evaluation order.</summary>
    public IReadOnlyList<SdfInstruction> Instructions => m_instructionsView;
    /// <summary>Gets the number of projected instructions.</summary>
    public int InstructionCount => m_instructions.Length;
    /// <summary>Gets the root mode the projection was built under.</summary>
    public SdfFieldRootMode RootMode { get; }
    /// <summary>Gets the atlas pixel content hash named by the admitted source (<see cref="SdfProgram.GlyphAtlas"/>).</summary>
    public ulong GlyphAtlas { get; }
    /// <summary>Gets the thinnest glyph stroke width named by the admitted source (<see cref="SdfProgram.GlyphStroke"/>).</summary>
    public float GlyphStroke { get; }
    /// <summary>Gets the conservative residual Lipschitz multiplier for the projected stream (<see cref="SdfProgram.StepScale"/>).</summary>
    public float StepScale { get; }

    IReadOnlyList<SdfInstanceRange> ISdfFieldSource.Instances => m_instances;
    ReadOnlySpan<SdfInstruction> ISdfFieldSource.InstructionsSpan => m_instructions.Span;
    bool ISdfFieldSource.Primeable => m_primeable;
    ReadOnlyMemory<SdfProgram.RootFrame> ISdfFieldSource.RootFrames => SdfProgram.FindRootFrames(instructions: m_instructions.Span);
    bool ISdfFieldSource.ScopesIntact => m_scopesIntact;

    /// <summary>Returns the admitted candidate-local step scale of a projected instruction, or 1 when unscaled.</summary>
    /// <param name="instructionIndex">The instruction's index in <see cref="Instructions"/>.</param>
    /// <returns>The scale in (0, 1].</returns>
    public float ShapeStepScaleAt(int instructionIndex) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: instructionIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: instructionIndex, other: m_instructions.Length);

        return (SdfProgram.TryFindByInstruction(entries: m_shapeStepScales.AsSpan(), found: out var match, indexOf: static entry => entry.InstructionIndex, instructionIndex: instructionIndex)
            ? match.Scale
            : 1f);
    }
    /// <summary>Returns the decoded relief masks carried by a projected instruction, or empty for any other instruction.</summary>
    /// <param name="instructionIndex">The instruction's index in <see cref="Instructions"/>.</param>
    /// <returns>The masks.</returns>
    public IReadOnlyList<SdfReliefMask> ReliefMasksAt(int instructionIndex) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: instructionIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: instructionIndex, other: m_instructions.Length);

        return (SdfProgram.TryFindByInstruction(entries: m_reliefMasks.AsSpan(), found: out var match, indexOf: static entry => entry.InstructionIndex, instructionIndex: instructionIndex)
            ? match.Masks
            : []);
    }
    /// <summary>Returns the values of the side-table entry a projected instruction names, or empty for none.</summary>
    /// <param name="instructionIndex">The instruction's index in <see cref="Instructions"/>.</param>
    /// <returns>The entry's values.</returns>
    public ReadOnlySpan<float> SideTableValues(int instructionIndex) =>
        SdfProgram.SideTableValuesOf(instructionIndex: instructionIndex, source: this);
    /// <summary>Projects a further subtree and binding view from this projection.</summary>
    /// <param name="indices">The indices in <see cref="Instructions"/> to keep, in order.</param>
    /// <param name="rootMode">The root mode to apply.</param>
    /// <param name="poses">Optional dynamic slot poses. When non-null, each <see cref="SdfOp.TransformDynamic"/> expands
    /// to <see cref="SdfOp.Translate"/> and <see cref="SdfOp.Rotate"/> if its slot is present, or is omitted if absent;
    /// when <see langword="null"/>, dynamic transforms remain unbound.</param>
    /// <param name="sampled">Optional sampled-field snapshot overrides keyed by handle.</param>
    /// <param name="unionShapes">Optional source indices whose <see cref="SdfOp.ShapeBlend"/> projects as
    /// <see cref="SdfBlendOp.Union"/>.</param>
    /// <returns>The projection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="indices"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An index lies outside <see cref="Instructions"/>.</exception>
    /// <exception cref="ArgumentException">The projected field scopes are unbalanced, nested past the supported depth,
    /// or close an empty scope.</exception>
    public SdfFieldProjection Project(
        IReadOnlyList<int> indices,
        SdfFieldRootMode rootMode = SdfFieldRootMode.None,
        IReadOnlyDictionary<int, DynamicTransform>? poses = null,
        IReadOnlyDictionary<int, SdfSampledSnapshot>? sampled = null,
        IReadOnlySet<int>? unionShapes = null
    ) {
        ArgumentNullException.ThrowIfNull(argument: indices);

        return ProjectFrom(
            indices: indices,
            poses: poses,
            rootMode: rootMode,
            sampled: sampled,
            source: this,
            unionShapes: unionShapes
        );
    }
    /// <summary>Projects all instructions of this projection under a new root mode or bindings.</summary>
    /// <param name="rootMode">The root mode to apply.</param>
    /// <param name="poses">Optional dynamic slot poses.</param>
    /// <param name="sampled">Optional sampled-field snapshot overrides keyed by handle.</param>
    /// <param name="unionShapes">Optional source indices whose <see cref="SdfOp.ShapeBlend"/> projects as
    /// <see cref="SdfBlendOp.Union"/>.</param>
    /// <returns>The projection.</returns>
    public SdfFieldProjection Project(
        SdfFieldRootMode rootMode = SdfFieldRootMode.None,
        IReadOnlyDictionary<int, DynamicTransform>? poses = null,
        IReadOnlyDictionary<int, SdfSampledSnapshot>? sampled = null,
        IReadOnlySet<int>? unionShapes = null
    ) => ProjectFrom(
        indices: null,
        poses: poses,
        rootMode: rootMode,
        sampled: sampled,
        source: this,
        unionShapes: unionShapes
    );
    /// <summary>Projects the instructions outside every instance and the whole of some instances, keeping those instances'
    /// ranges (renumbered for the projected stream), so an evaluator of the projection culls each instance by its
    /// certificate as an evaluator of this projection does. Where every compose outside a scope is a hard union, the
    /// projection's solid is the union of the kept instances' solids and the instructions outside every instance.</summary>
    /// <param name="instances">The indices in this projection's instances to keep, in any order.</param>
    /// <returns>The projection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="instances"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An index names no instance of this projection.</exception>
    public SdfFieldProjection ProjectInstances(IReadOnlyList<int> instances) {
        ArgumentNullException.ThrowIfNull(argument: instances);

        using var scratch = new NativeStorage();
        var keep = scratch.Buffer<bool>(m_instances.Count);
        var owner = scratch.Buffer<int>(m_instructions.Length);

        foreach (var instance in instances) {
            ArgumentOutOfRangeException.ThrowIfNegative(value: instance, paramName: nameof(instances));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: instance, other: m_instances.Count, paramName: nameof(instances));
            keep[instance] = true;
        }
        owner.GetSpan().Fill(-1);
        for (var instance = 0; (instance < m_instances.Count); instance++) {
            for (var row = m_instances[instance].First; (row < m_instances[instance].End); row++) { owner[row] = instance; }
        }

        var indices = scratch.Buffer<int>(0, m_instructions.Length);
        var kept = new List<SdfInstanceRange>(capacity: instances.Count);

        for (var row = 0; (row < m_instructions.Length);) {
            var instance = owner[row];

            if (instance < 0) {
                indices.Add(item: row);
                row++;
                continue;
            }

            var range = m_instances[instance];

            if (keep[instance]) {
                var first = indices.Length;

                for (var held = range.First; (held < range.End); held++) { indices.Add(item: held); }
                kept.Add(item: (range with { End = (first + (range.End - range.First)), First = first }));
            }
            row = range.End;
        }

        return ProjectFrom(
            indices: new MemoryList<int>(indices.Memory),
            keptInstances: [.. kept],
            poses: null,
            rootMode: SdfFieldRootMode.None,
            sampled: null,
            source: this,
            unionShapes: null
        );
    }

    bool ISdfFieldSource.TryConvexPolygonVertices(int instructionIndex, out Vector2[] vertices) =>
        SdfProgram.TryFindConvexPolygonVertices(convexPolygonProfiles: m_convexPolygonProfiles, instructionIndex: instructionIndex, vertices: out vertices);
    bool ISdfFieldSource.TrySweepCurve(int instructionIndex, out SdfSweepCurve curve) =>
        SdfProgram.TryFindSweepCurve(curve: out curve, instructionIndex: instructionIndex, sweepCurves: m_sweepCurves);
    bool ISdfFieldSource.TryPathEdges(int instructionIndex, out IReadOnlyList<SdfPathEdge> edges) =>
        SdfProgram.TryFindPathEdges(edges: out edges, instructionIndex: instructionIndex, paths: m_paths);
    bool ISdfFieldSource.TrySampledRegion(int handle, out int dimX, out int dimY, out int dimZ, out SdfSampledSnapshot snapshot) {
        if ((m_sampled is not null) && m_sampled.TryGetValue(key: handle, value: out var entry)) {
            dimX = entry.DimX;
            dimY = entry.DimY;
            dimZ = entry.DimZ;
            snapshot = entry.Snapshot;
            return true;
        }

        dimX = 0;
        dimY = 0;
        dimZ = 0;
        snapshot = null!;
        return false;
    }

    // Projects a subtree (or whole stream when indices is null) from any admitted ISdfFieldSource in one linear pass.
    // Side-table and mask lists allocate only when the projected stream actually contains such an entry, and relief
    // masks travel directly on their ReliefOwner rather than via GPU adjacency rows (unless instance ranges are
    // preserved verbatim: the whole program's, or keptInstances, ranges renumbered for indices that keep each of them
    // whole, ProjectInstances).
    internal static SdfFieldProjection ProjectFrom<TSource>(
        TSource source,
        IReadOnlyList<int>? indices,
        SdfFieldRootMode rootMode,
        IReadOnlyDictionary<int, DynamicTransform>? poses,
        IReadOnlyDictionary<int, SdfSampledSnapshot>? sampled,
        IReadOnlySet<int>? unionShapes,
        IReadOnlyList<SdfInstanceRange>? keptInstances = null,
        NativeStorage? storage = null
    ) where TSource : ISdfFieldSource {
        var sourceInstructions = source.InstructionsSpan;
        var count = (indices?.Count ?? sourceInstructions.Length);
        var includeDetail = ((rootMode & SdfFieldRootMode.IncludeDetail) != 0);
        var preserveInstances = ((keptInstances is { Count: > 0 }) ||
            ((indices is null) && ((rootMode & SdfFieldRootMode.Unculled) == 0) && (poses is null) && (unionShapes is null) && (source.Instances.Count > 0)));
        // A retained query projection follows its field. An independent projection can outlive its source.
        var projected = storage?.Buffer<SdfInstruction>(0, count) ?? OwnedBuffer<SdfInstruction>.Standalone(0, count);
        List<(int InstructionIndex, Vector2[] Vertices)>? polygons = null;
        List<SdfSweepCurve>? sweeps = null;
        List<SdfCompiledPath>? paths = null;
        List<(int InstructionIndex, IReadOnlyList<SdfReliefMask> Masks)>? reliefMasks = null;
        List<(int InstructionIndex, float Scale)>? shapeScales = null;
        Dictionary<int, SampledEntry>? sampledMap = null;

        Span<int> shapeCountAtOpen = stackalloc int[SdfProgramBuilder.MaxFieldScopeDepth];
        var scopeDepth = 0;
        var shapeCount = 0;
        // Every intact PushField..PopField scope carries source's baked PopField.Data1.Y clamp (≤ 1-Lipschitz), so a
        // projection composed at the root solely from intact scopes (or locally clamped shapes) with maximum-Lipschitz
        // blends and no root reliefs is certified 1-Lipschitz even when another part of source lowered source.StepScale.
        // Binding poses keeps the certificate: the substitution below replaces the only dynamic-slot op, TransformDynamic,
        // with a Translate and a normalized Rotate, or drops it (the identity), and an isometry changes no scope's slope.
        var scopesIntact = source.ScopesIntact;
        var rootStepScaleUnit = scopesIntact;
        var expectedSourceIndex = -1;

        for (var at = 0; (at < count); at++) {
            var sourceIndex = ((indices is not null) ? indices[at] : at);

            ArgumentOutOfRangeException.ThrowIfNegative(value: sourceIndex, paramName: nameof(indices));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: sourceIndex, other: sourceInstructions.Length, paramName: nameof(indices));

            if (scopeDepth > 0) {
                if (sourceIndex != expectedSourceIndex) {
                    scopesIntact = false;
                    rootStepScaleUnit = false;
                }
                expectedSourceIndex = (sourceIndex + 1);
            }

            var instruction = sourceInstructions[sourceIndex];
            var stream = SdfFieldOps.StreamOf(value: instruction.Op);

            // Relief masks travel as operands on their ReliefOwner; drop dead GPU adjacency rows unless preserving
            // whole-program instance ranges verbatim.
            if ((stream == SdfReliefStreamRole.ReliefRow) && !preserveInstances) {
                continue;
            }

            if ((poses is not null) && ((SdfFieldOps.ResourcesOf(value: instruction.Op) & SdfFieldResource.DynamicSlot) != 0)) {
                if (poses.TryGetValue(key: ((int)instruction.Data0.X), value: out var pose)) {
                    var turn = Quaternion.Normalize(value: pose.Orientation);

                    projected.Add(item: new SdfInstruction(Blend: 0u, Data0: new Vector4(value: pose.Position, w: 0f), Data1: Vector4.Zero, Material: 0u, Op: SdfOp.Translate, Shape: 0u));
                    projected.Add(item: new SdfInstruction(Blend: 0u, Data0: new Vector4(w: turn.W, x: turn.X, y: turn.Y, z: turn.Z), Data1: Vector4.Zero, Material: 0u, Op: SdfOp.Rotate, Shape: 0u));
                }
                continue;
            }

            if (instruction.Op == SdfOp.PushField) {
                if (scopeDepth == 0) { expectedSourceIndex = (sourceIndex + 1); }
                scopeDepth++;
                if (scopeDepth > SdfProgramBuilder.MaxFieldScopeDepth) {
                    throw new ArgumentException(message: $"Projected instruction {projected.Length} opens field-scope depth {scopeDepth}, above the supported maximum {SdfProgramBuilder.MaxFieldScopeDepth}.", paramName: nameof(indices));
                }
                shapeCountAtOpen[(scopeDepth - 1)] = shapeCount;
                projected.Add(item: instruction);
                continue;
            }

            if (instruction.Op == SdfOp.PopField) {
                if (scopeDepth == 0) {
                    throw new ArgumentException(message: $"Projected instruction {projected.Length} closes a field scope when no PushField is open.", paramName: nameof(indices));
                }
                if (shapeCount == shapeCountAtOpen[(scopeDepth - 1)]) {
                    throw new ArgumentException(message: $"Projected instruction {projected.Length} closes a field scope that emitted no shape.", paramName: nameof(indices));
                }
                scopeDepth--;
                if (scopeDepth == 0) {
                    expectedSourceIndex = -1;
                    if (SdfFieldBlends.LipschitzOf(value: ((SdfBlendOp)instruction.Blend)) != SdfBlendLipschitzAction.Maximum) {
                        rootStepScaleUnit = false;
                    }
                }
                projected.Add(item: instruction);
                continue;
            }

            if (instruction.Op == SdfOp.ShapeBlend) {
                if (includeDetail && instruction.Detail) {
                    instruction = instruction with { Detail = false };
                }
                if ((unionShapes is not null) && unionShapes.Contains(item: sourceIndex)) {
                    instruction = instruction with { Blend = ((uint)SdfBlendOp.Union) };
                }

                var projectedIndex = projected.Length;

                projected.Add(item: instruction);
                shapeCount++;

                var stepScale = source.ShapeStepScaleAt(instructionIndex: sourceIndex);

                if (stepScale < 1f) {
                    (shapeScales ??= []).Add(item: (projectedIndex, stepScale));
                }
                if ((scopeDepth == 0) && ((stepScale >= 1f) || (SdfFieldBlends.LipschitzOf(value: ((SdfBlendOp)instruction.Blend)) != SdfBlendLipschitzAction.Maximum))) {
                    rootStepScaleUnit = false;
                }

                switch ((SdfShapeType)instruction.Shape) {
                    case SdfShapeType.ConvexPolygon: {
                            if (source.TryConvexPolygonVertices(instructionIndex: sourceIndex, vertices: out var vertices)) {
                                (polygons ??= []).Add(item: (projectedIndex, vertices));
                            }
                            break;
                        }
                    case SdfShapeType.Sweep: {
                            if (source.TrySweepCurve(curve: out var curve, instructionIndex: sourceIndex)) {
                                (sweeps ??= []).Add(item: (curve with { InstructionIndex = projectedIndex }));
                            }
                            break;
                        }
                    case SdfShapeType.Path: {
                            if (source.TryPathEdges(edges: out var edges, instructionIndex: sourceIndex)) {
                                (paths ??= []).Add(item: new SdfCompiledPath(Edges: edges, InstructionIndex: projectedIndex));
                            }
                            break;
                        }
                    case SdfShapeType.SampledRegion: {
                            var handle = ((int)BitConverter.SingleToUInt32Bits(value: instruction.Data1.Z));

                            if (((sampledMap is null) || !sampledMap.ContainsKey(key: handle)) &&
                                source.TrySampledRegion(dimX: out var dimX, dimY: out var dimY, dimZ: out var dimZ, handle: handle, snapshot: out var baseSnapshot)) {
                                var chosen = (((sampled is not null) && sampled.TryGetValue(key: handle, value: out var overrideSnapshot))
                                    ? overrideSnapshot
                                    : baseSnapshot);

                                (sampledMap ??= []).Add(key: handle, value: new SampledEntry(DimX: dimX, DimY: dimY, DimZ: dimZ, Snapshot: chosen));
                            }
                            break;
                        }
                }
                continue;
            }

            if ((scopeDepth == 0) && (SdfFieldOps.CompositionLipschitzOf(value: instruction.Op) is SdfCompositionLipschitzAction.Displace or SdfCompositionLipschitzAction.NoiseDisplace or SdfCompositionLipschitzAction.CellDisplace)) {
                rootStepScaleUnit = false;
            }

            if (stream == SdfReliefStreamRole.ReliefOwner) {
                var projectedIndex = projected.Length;
                var masks = source.ReliefMasksAt(instructionIndex: sourceIndex);

                if (masks.Count > 0) {
                    (reliefMasks ??= []).Add(item: (projectedIndex, masks));
                }
                projected.Add(item: (preserveInstances ? instruction : (instruction with { Material = 0u })));
                continue;
            }

            projected.Add(item: instruction);
        }

        if (scopeDepth != 0) {
            throw new ArgumentException(message: "The projected instruction stream ends with an open PushField scope.", paramName: nameof(indices));
        }

        ReadOnlyMemory<SdfInstruction> rows = projected.Memory;
        var instances = keptInstances ?? (preserveInstances ? source.Instances.ToArray() : Array.Empty<SdfInstanceRange>());
        var primeable = ((instances.Count > 0) && SdfProgram.ComposesByHardUnion(instructions: rows.Span, parts: false));
        var projectedStepScale = (((source.StepScale >= 1f) || rootStepScaleUnit) ? 1f : source.StepScale);

        return new SdfFieldProjection(
            convexPolygonProfiles: ((polygons is null) ? [] : [.. polygons]),
            glyphAtlas: source.GlyphAtlas,
            glyphStroke: source.GlyphStroke,
            instances: instances,
            instructions: rows,
            paths: ((paths is null) ? [] : [.. paths]),
            primeable: primeable,
            reliefMasks: ((reliefMasks is null) ? [] : [.. reliefMasks]),
            rootMode: rootMode,
            sampled: sampledMap,
            scopesIntact: scopesIntact,
            shapeStepScales: ((shapeScales is null) ? [] : [.. shapeScales]),
            stepScale: projectedStepScale,
            sweepCurves: ((sweeps is null) ? [] : [.. sweeps])
        );
    }
}
