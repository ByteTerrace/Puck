using System.Numerics;
using System.Runtime.InteropServices;

namespace Puck.SignedDistance;

public sealed partial class SdfProgramBuilder {
    /// <summary>A boundary between complete instance emissions in this builder.</summary>
    public readonly record struct EmissionMark(int Instructions, int Instances, int Polygons, int Paths, int Curves, int Windows, int Shapes, int Materials, int Screens, int Scopes, int Samples, int EmitterFaces, int BakeUnions);
    /// <summary>A retained emission sharing its immutable profile tables. Scope membership is rebound on append,
    /// so retaining an emission holds no reference to the builder that emitted it.</summary>
    public sealed class Emission {
        internal Emission() { }

        internal SdfSweepCurve[] Curves { get; init; } = [];
        internal SdfSampledBinding[] Samples { get; init; } = [];
        internal int First { get; init; }
        // The builder's instance count at the emission's mark, by which an emitter face's instance
        // (SdfScreenSurface.Instance) is relocated as the instructions are by First.
        internal int FirstInstance { get; init; }
        // The builder's bake-union count at the emission's mark and the unions the emission opened, by which its
        // instances' unions (SdfInstanceRange.BakeUnion) are renumbered as it is appended.
        internal int FirstBakeUnion { get; init; }
        internal int BakeUnions { get; init; }
        internal (int InstructionIndex, int ReachPerUnit, int RawValue)? Fold { get; init; }
        // The atlas pixels the emission's glyphs sample (SdfProgram.GlyphAtlas), default when it holds no glyph.
        internal Puck.Assets.AssetContentHash GlyphAtlas { get; init; }
        // The thinnest stroke of the emission's glyphs (SdfProgram.GlyphStroke), infinity when it holds no glyph.
        internal float GlyphStroke { get; init; } = float.PositiveInfinity;
        internal SdfInstanceRange[] Instances { get; init; } = [];
        // The emitter faces the emission declared (SdfProgramBuilder.EmitterFace), renumbered as it is appended.
        internal SdfScreenSurface[] EmitterFaces { get; init; } = [];
        internal SdfInstruction[] Instructions { get; init; } = [];
        internal int Materials { get; init; }
        // The first row of the palette run the emission names alone, from it to Materials, or -1 for an emission that names
        // another row and so appends only at the material ids it was emitted at.
        internal int PaletteBase { get; init; } = -1;
        internal SdfCompiledPath[] Paths { get; init; } = [];
        internal (int InstructionIndex, Vector2[] Vertices)[] Polygons { get; init; } = [];
        internal (int InstructionIndex, int ReachPerUnit, SdfOp Op)? Recolor { get; init; }
        internal int? ScopeBase { get; init; }
        internal int Shapes { get; init; }
        internal (SdfOp Op, int Material, long MaxDelta, bool Scoped)[] Windows { get; init; } = [];
    }

    /// <summary>Marks the start of an emission with no instance or field scope open. Register materials and screens before
    /// this boundary; retained instances name those existing rows.</summary>
    public EmissionMark MarkEmission() {
        RequireEmissionBoundary();
        return new(m_instructions.Count, m_instances.Count, m_convexPolygonProfiles.Count, m_paths.Count, m_sweepCurves.Count, m_materialRecolorWindows.Count, m_shapeCount, MaterialEnd, m_screenSurfaces.Count, m_materialScopes.Count, m_sampledBindings.Count, m_emitterFaces.Count, m_bakeUnions);
    }
    /// <summary>Retains the completed instances since a mark. Materials remain registered by the caller.</summary>
    public Emission RetainEmission(EmissionMark mark) => Retain(mark: mark, paletteBase: -1);
    /// <summary>Retains the completed instances since a mark with the palette they were emitted against: the run of
    /// materials from <paramref name="paletteBase"/> to the mark, which the caller registered just before it. When every
    /// palette row the emission names (its shapes', recolor windows' and emitter faces' materials) lies in that run, the
    /// emission appends wherever the caller registers the same palette again
    /// (<see cref="AppendEmission(Emission, int)"/>), so a palette that moves because rows before it came or went keeps
    /// its emission. An emission naming any other row appends only at the ids it was emitted at, as
    /// <see cref="RetainEmission(EmissionMark)"/>'s does.</summary>
    /// <param name="mark">The mark the emission began at.</param>
    /// <param name="paletteBase">The palette's first material id.</param>
    /// <returns>The retained emission.</returns>
    /// <exception cref="InvalidOperationException">The builder is not between instances, field scopes and bake unions,
    /// or a material, screen or material scope was registered after the mark.</exception>
    public Emission RetainEmission(EmissionMark mark, int paletteBase) =>
        Retain(mark: mark, paletteBase: (NamesOnlyPalette(first: paletteBase, mark: mark) ? paletteBase : -1));

    // Whether every palette row the instructions, recolor windows and emitter faces since a mark name lies in the run from
    // `first` to the builder's material end: a shape's material below the screen sentinels (the one instruction lane that
    // names a palette row, as Build's palette gate reads it), a window's base material and an emitter face's material.
    private bool NamesOnlyPalette(EmissionMark mark, int first) {
        var end = MaterialEnd;

        if ((first < 0) || (first > end)) { return false; }

        bool Holds(int material) => ((material >= first) && (material < end));

        foreach (var instruction in CollectionsMarshal.AsSpan(list: m_instructions)[mark.Instructions..]) {
            if ((instruction.Op == SdfOp.ShapeBlend) && (instruction.Material < ((uint)ScreenMaterialId)) && !Holds(material: ((int)instruction.Material))) { return false; }
        }
        for (var index = mark.Windows; (index < m_materialRecolorWindows.Count); index++) {
            if (!Holds(material: m_materialRecolorWindows[index].Material)) { return false; }
        }
        foreach (var face in CollectionsMarshal.AsSpan(list: m_emitterFaces)[mark.EmitterFaces..]) {
            if ((face.EmitterMaterial >= 0) && !Holds(material: face.EmitterMaterial)) { return false; }
        }
        return true;
    }
    private Emission Retain(EmissionMark mark, int paletteBase) {
        RequireEmissionBoundary();
        if ((mark.Materials != MaterialEnd) || (mark.Screens != m_screenSurfaces.Count) || (mark.Scopes != m_materialScopes.Count)) {
            throw new InvalidOperationException(message: "A retained emission must use materials and screens registered before its mark.");
        }
        var scope = ((m_materialScopes.Count == 0) ? null : m_materialScopes[^1]);
        var windowCount = (m_materialRecolorWindows.Count - mark.Windows);
        var windows = ((windowCount == 0) ? [] : new (SdfOp Op, int Material, long MaxDelta, bool Scoped)[windowCount]);

        for (var index = 0; (index < windows.Length); index++) {
            var window = m_materialRecolorWindows[(index + mark.Windows)];

            if (!ReferenceEquals(objA: window.Scope, objB: scope)) {
                throw new InvalidOperationException(message: "A retained emission cannot register material scopes of its own.");
            }
            windows[index] = (window.Op, window.Material, window.MaxDelta, (window.Scope is not null));
        }
        var instructions = CollectionsMarshal.AsSpan(list: m_instructions)[mark.Instructions..].ToArray();
        var glyphs = false;

        for (var index = 0; (index < instructions.Length); index++) {
            if ((instructions[index].Op == SdfOp.ShapeBlend) && (instructions[index].Shape == ((uint)SdfShapeType.Glyph))) {
                glyphs = true;
                break;
            }
        }

        return new Emission {
            First = mark.Instructions,
            FirstInstance = (m_instanceBase + mark.Instances),
            FirstBakeUnion = mark.BakeUnions,
            BakeUnions = (m_bakeUnions - mark.BakeUnions),
            GlyphAtlas = (glyphs ? m_glyphAtlas : default),
            GlyphStroke = (glyphs ? m_glyphStroke : float.PositiveInfinity),
            Instructions = instructions,
            Instances = CollectionsMarshal.AsSpan(list: m_instances)[mark.Instances..].ToArray(),
            Polygons = CollectionsMarshal.AsSpan(list: m_convexPolygonProfiles)[mark.Polygons..].ToArray(),
            Paths = CollectionsMarshal.AsSpan(list: m_paths)[mark.Paths..].ToArray(),
            Curves = CollectionsMarshal.AsSpan(list: m_sweepCurves)[mark.Curves..].ToArray(),
            Samples = CollectionsMarshal.AsSpan(list: m_sampledBindings)[mark.Samples..].ToArray(),
            EmitterFaces = CollectionsMarshal.AsSpan(list: m_emitterFaces)[mark.EmitterFaces..].ToArray(),
            Windows = windows,
            Materials = MaterialEnd,
            PaletteBase = paletteBase,
            ScopeBase = scope?.MaterialBase,
            Shapes = (m_shapeCount - mark.Shapes),
            Recolor = m_materialRecolor,
            Fold = m_positionalFold,
        };
    }
    /// <summary>Returns whether the current palette and material scope match a retained emission's.</summary>
    public bool CanAppendEmission(Emission emission) => ((emission.Materials == MaterialEnd) && ScopeHolds(emission: emission));
    /// <summary>Returns whether a retained emission appends with the palette the caller has just registered from
    /// <paramref name="paletteBase"/>: one retained with its palette (<see cref="RetainEmission(EmissionMark, int)"/>)
    /// where that palette is as long as the one it was emitted against, wherever it now starts; any other where the
    /// palette and material scope match its own (<see cref="CanAppendEmission(Emission)"/>).</summary>
    /// <param name="emission">The retained emission.</param>
    /// <param name="paletteBase">The first material id of the palette registered for it, which ends at the builder's
    /// material count.</param>
    /// <returns>Whether <see cref="AppendEmission(Emission, int)"/> takes it.</returns>
    public bool CanAppendEmission(Emission emission, int paletteBase) {
        ArgumentNullException.ThrowIfNull(emission);
        return (((emission.PaletteBase >= 0) && (paletteBase >= 0))
            ? (((MaterialEnd - paletteBase) == (emission.Materials - emission.PaletteBase)) && ScopeHolds(emission: emission))
            : CanAppendEmission(emission: emission));
    }
    /// <summary>Appends a retained emission using the same material ids, relocating its instruction references.</summary>
    public void AppendEmission(Emission emission) {
        ArgumentNullException.ThrowIfNull(emission);
        if (!CanAppendEmission(emission: emission)) {
            throw new InvalidOperationException(message: "A retained emission requires the same palette and material scope base.");
        }
        Append(emission: emission, materialShift: 0);
    }
    /// <summary>Appends a retained emission with the palette the caller has just registered from
    /// <paramref name="paletteBase"/> (<see cref="CanAppendEmission(Emission, int)"/>): every palette row it names moves
    /// with the palette, and its instruction references are relocated.</summary>
    /// <param name="emission">The retained emission.</param>
    /// <param name="paletteBase">The first material id of the palette registered for it.</param>
    /// <exception cref="InvalidOperationException">The emission does not append with that palette.</exception>
    public void AppendEmission(Emission emission, int paletteBase) {
        ArgumentNullException.ThrowIfNull(emission);
        if (!CanAppendEmission(emission: emission, paletteBase: paletteBase)) {
            throw new InvalidOperationException(message: "A retained emission requires a palette of its own length and the same material scope base.");
        }
        Append(emission: emission, materialShift: (((emission.PaletteBase >= 0) && (paletteBase >= 0)) ? (paletteBase - emission.PaletteBase) : 0));
    }

    private bool ScopeHolds(Emission emission) => (emission.ScopeBase == ((m_materialScopes.Count == 0) ? null : m_materialScopes[^1].MaterialBase));
    // Appends an emission the caller judged appendable, its palette rows moved by materialShift.
    private void Append(Emission emission, int materialShift) {
        RequireEmissionBoundary();
        if ((m_instanceBase + m_instances.Count + emission.Instances.Length) > MaxInstances) {
            throw new SdfProgramCapacityException(capacity: "instances", limit: MaxInstances, message: $"A program may declare at most {MaxInstances} instances.");
        }
        if (emission.GlyphAtlas != default) { SampleGlyphAtlas(atlas: emission.GlyphAtlas); }
        m_glyphStroke = MathF.Min(x: m_glyphStroke, y: emission.GlyphStroke);
        var offset = (m_instructions.Count - emission.First);
        var instanceBase = (m_instanceBase + m_instances.Count);
        // A union is named by the builder's count when it opened, so the emission's unions take the counts they would
        // have opened at here: two emissions appended side by side never share one.
        var unionOffset = (m_bakeUnions - emission.FirstBakeUnion);

        if (materialShift == 0) {
            m_instructions.AddRange(collection: emission.Instructions);
        } else {
            // Only a shape's material names a palette row (Build's palette gate); a screen sentinel stays as it is.
            foreach (var instruction in emission.Instructions) {
                m_instructions.Add(item: (((instruction.Op == SdfOp.ShapeBlend) && (instruction.Material < ((uint)ScreenMaterialId)))
                    ? (instruction with { Material = ((uint)(((int)instruction.Material) + materialShift)) })
                    : instruction));
            }
        }
        foreach (var instance in emission.Instances) {
            m_instances.Add(item: instance with {
                BakeUnion = ((instance.BakeUnion < 0) ? -1 : (instance.BakeUnion + unionOffset)),
                End = (instance.End + offset),
                First = (instance.First + offset),
            });
        }
        m_bakeUnions += emission.BakeUnions;
        foreach (var polygon in emission.Polygons) {
            m_convexPolygonProfiles.Add(item: ((polygon.InstructionIndex + offset), polygon.Vertices));
        }
        foreach (var path in emission.Paths) {
            m_paths.Add(item: ((offset == 0) ? path : path with { InstructionIndex = (path.InstructionIndex + offset) }));
        }
        foreach (var curve in emission.Curves) {
            m_sweepCurves.Add(item: curve with { InstructionIndex = (curve.InstructionIndex + offset) });
        }
        foreach (var sample in emission.Samples) {
            m_sampledBindings.Add(item: sample with { InstructionIndex = (sample.InstructionIndex + offset) });
        }
        foreach (var face in emission.EmitterFaces) {
            m_emitterFaces.Add(item: face with { ScreenIndex = m_emitterFaces.Count, Instance = (face.Instance - emission.FirstInstance + instanceBase), EmitterMaterial = ((face.EmitterMaterial < 0) ? face.EmitterMaterial : (face.EmitterMaterial + materialShift)) });
        }
        foreach (var window in emission.Windows) {
            m_materialRecolorWindows.Add(item: (window.Op, (window.Material + materialShift), window.MaxDelta, (window.Scoped ? m_materialScopes[^1] : null)));
        }
        m_shapeCount += emission.Shapes;
        if (emission.Instructions.Length > 0) {
            m_materialRecolor = ((emission.Recolor is { } recolor) ? ((recolor.InstructionIndex + offset), recolor.ReachPerUnit, recolor.Op) : null);
            m_positionalFold = ((emission.Fold is { } fold) ? ((fold.InstructionIndex + offset), fold.ReachPerUnit, fold.RawValue) : null);
        }
    }

    private void RequireEmissionBoundary() {
        if ((m_openInstanceFirst >= 0) || (m_fieldScopes is { Count: > 0 }) || (m_bakeUnionMembers >= 0)) {
            throw new InvalidOperationException(message: "A retained emission must begin and end between instances, field scopes and bake unions.");
        }
    }
}
