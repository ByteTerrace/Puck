using System.Runtime.InteropServices;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    private SdfShadeProgram? m_shadeDefault;
    private SdfProgram? m_shadeDefaultProgram;
    private uint m_shadeDefaultFirst;
    // The default program's readiness bits (PublishShadeSelection), which the pass block's shadeDemand.w carries.
    private uint m_shadeDefaultReady;
    // The shading tail PackShadePrograms last packed: its words, each view's bindings and table vector (zero for none),
    // the distinct tables, and a revision that moves with every repack.
    private int m_shadeTailWords;

    private SdfViewShade.Bindings?[] m_shadeViewBindings = [];
    // The particle emitters' programs the shading tail holds, in emitter order, and each one's binding (two vectors in the
    // tail, SdfAppearance.WriteShadeBinding) by program, which an emitter's sampled words name
    // (SdfFrameSampled.EmitterShadeWord); the revision moves whenever a binding's place may have, so the sampled table
    // writes its emitters again.
    private SdfShadeProgram[] m_shadeParticlePrograms = [];
    private readonly Dictionary<SdfShadeProgram, uint> m_particleShadeBindings = new(comparer: ReferenceEqualityComparer.Instance);
    private int m_particleShadeRevision;
    private uint[] m_shadeViewFirsts = [];
    // Each view's gloss table vector (zero for a view that reads its materials' row 23).
    private uint[] m_shadeGlossFirsts = [];
    private (SdfViewShade.Bindings Bindings, uint First)[] m_shadeViewTables = [];

    private long m_shadeViewRevision;
    private (SdfProgram Program, SdfShadePipelines[] Selection)? m_shadePublished;
    private (SdfAppearance Appearance, SdfShadeProgram? Default, long Views, long HostGlass, SdfShadePipelines[] Ready)? m_glassSelectionKey;

    private SdfShadePipelines[] m_glassSelection = [];
    private (SdfAppearance Appearance, SdfShadeProgram? Default, long Views, SdfKernel Kernel, SdfShadePipelines[] Ready)? m_opaqueSelectionKey;
    private SdfShadePipelines[] m_opaqueSelection = [];
    private (SdfAppearance Appearance, SdfShadeProgram? Default, long Views, SdfShadePipelines[] Ready)? m_paintedFallbackKey;
    private bool m_paintedFallback;
    private (SdfAppearance Appearance, SdfShadeProgram? Default)? m_paintedPlainKey;
    private bool m_paintedPlain;
    private (SdfAppearance Appearance, SdfShadeProgram? Default, long Views)? m_paintedIdentitiesKey;
    private HashSet<string> m_paintedIdentities = new(comparer: StringComparer.Ordinal);
    private (SdfAppearance Appearance, SdfShadeProgram? Default, long Views)? m_layeredIdentitiesKey;
    private HashSet<string> m_layeredIdentities = new(comparer: StringComparer.Ordinal);

    private (SdfAppearance Appearance, SdfShadeProgram? Default, long Views, long HostGlass)? m_glassAllIdentitiesKey;

    private IReadOnlySet<string> m_glassAllIdentities = new HashSet<string>(comparer: StringComparer.Ordinal);

    private (SdfAppearance Appearance, SdfShadeProgram? Default, long HostGlass)? m_glassBaseKey;

    private SdfShadeProgram[] m_glassPrograms = [];
    private HashSet<string> m_glassBaseIdentities = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<SdfViewShade.Bindings, SdfShadeProgram[]> m_glassViewPrograms = new(comparer: ReferenceEqualityComparer.Instance);

    private IReadOnlyList<SdfMeshDraw>? m_hostDraws;
    private long m_hostDrawRevision;

    private int[] m_hostGlassMaterials = [];

    private long m_hostGlassRevision;

    // Derives the sorted distinct material indices carried by host-supplied glass draws (frame.MeshDraws where Glass is
    // true), bumping the host-glass revision only when that set changes. PrepareShade keys on the revision so host glass
    // draws added, removed or remapped trigger specialization updates without reacting to unrelated draw moves.
    internal long HostGlassRevision(SdfFrame frame) {
        if (ReferenceEquals(objA: m_hostDraws, objB: frame.MeshDraws) && (m_hostDrawRevision == frame.MeshDrawsRevision)) {
            return m_hostGlassRevision;
        }
        m_hostDraws = frame.MeshDraws;
        m_hostDrawRevision = frame.MeshDrawsRevision;
        HashSet<int>? materials = null;

        for (var i = 0; (i < m_hostDraws.Count); i++) {
            var draw = m_hostDraws[i];

            if (!draw.Glass) { continue; }
            materials ??= [];
            if (draw.MaterialIndices is { } indices) {
                for (var j = 0; (j < indices.Count); j++) { materials.Add(item: indices[j]); }
            } else if (draw.Mesh is { HasTriangleMaterials: true } mesh) {
                for (var level = 0; (level <= mesh.Levels.Count); level++) {
                    foreach (var offset in mesh.MaterialOffsets(level: level)) { materials.Add(item: unchecked((draw.Material + ((int)offset)))); }
                }
            } else {
                materials.Add(item: draw.Material);
            }
        }
        int[] next;

        if ((materials is null) || (materials.Count == 0)) {
            next = [];
        } else {
            next = [.. materials];
            Array.Sort(array: next);
        }
        if (!m_hostGlassMaterials.AsSpan().SequenceEqual(other: next)) {
            m_hostGlassMaterials = next;
            m_hostGlassRevision++;
            m_glassViewPrograms.Clear();
        }
        return m_hostGlassRevision;
    }

    // The single cached walk over palette glass materials and host glass draws' own materials, producing both the
    // distinct shade programs (for dispatch pricing) and their identities (for specialization needs and glass selection).
    private long UpdateGlassMaterials(SdfFrame frame) {
        var hostGlass = HostGlassRevision(frame: frame);
        var key = (frame.Program.Appearance, frame.ShadeDefault, hostGlass);

        if (m_glassBaseKey == key) { return hostGlass; }
        var materials = frame.Program.Appearance.Materials;
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);
        var list = new List<SdfShadeProgram>();

        void Add(int index) {
            if ((((uint)index) < ((uint)materials.Count)) && ((materials[index].Shade ?? frame.ShadeDefault) is { } shade) && seen.Add(item: shade.Identity)) {
                list.Add(item: shade);
            }
        }
        for (var i = 0; (i < materials.Count); i++) {
            if (materials[i].IsGlass) { Add(index: i); }
        }
        for (var i = 0; (i < m_hostGlassMaterials.Length); i++) {
            Add(index: m_hostGlassMaterials[i]);
        }
        m_glassPrograms = [.. list];
        m_glassBaseIdentities = seen;
        m_glassBaseKey = key;
        return hostGlass;
    }
    private IReadOnlyList<SdfShadeProgram> GlassProgramsOf(SdfViewShade.Bindings bindings) {
        if (m_hostGlassMaterials.Length == 0) { return bindings.GlassPrograms; }
        if (m_glassViewPrograms.TryGetValue(key: bindings, value: out var cached)) { return cached; }
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);
        var list = new List<SdfShadeProgram>(capacity: (bindings.GlassPrograms.Count + m_hostGlassMaterials.Length));

        foreach (var shade in bindings.GlassPrograms) {
            if (seen.Add(item: shade.Identity)) { list.Add(item: shade); }
        }
        for (var i = 0; (i < m_hostGlassMaterials.Length); i++) {
            var index = m_hostGlassMaterials[i];

            if ((((uint)index) < ((uint)bindings.ByMaterial.Count)) && seen.Add(item: bindings.ByMaterial[index].Identity)) {
                list.Add(item: bindings.ByMaterial[index]);
            }
        }
        cached = [.. list];
        m_glassViewPrograms.Add(key: bindings, value: cached);
        return cached;
    }

    // The distinct shade programs a view's glass materials run (palette glass materials plus any host glass draw's own
    // materials): the view's own bindings' where it binds its materials a program of its own.
    internal IReadOnlyList<SdfShadeProgram> GlassShadePrograms(SdfFrame frame, int view) {
        _ = UpdateGlassMaterials(frame: frame);
        return ((frame.ShadeBindingsOf(view: view) is { } bindings)
            ? GlassProgramsOf(bindings: bindings)
            : m_glassPrograms);
    }
    // Baked glass groups contain only glass shapes (SdfProgram.IsGlassRange), and host glass draws contribute their own
    // materials (HostGlassRevision). Both paths still interpret mixed interface stacks. A unit built without the glass
    // kernel (its program ran on no glass when it was requested) leaves its glass pixels to the interpreter, as their
    // readiness says.
    // The published units whose programs can shade an opaque pixel (non-glass palette materials, any host non-glass draw
    // using a glass palette slot, and any view's non-glass overrides), so glass-only or particle-only programs never
    // dispatch across opaque tiles.
    internal SdfShadePipelines[] OpaqueShadeSelection(SdfFrame frame, SdfShadePipelines[] ready, SdfKernel kernel) {
        if (ready.Length == 0) { return ready; }

        var key = (frame.Program.Appearance, frame.ShadeDefault, m_shadeViewRevision, kernel, ready);

        if (m_opaqueSelectionKey != key) {
            var materials = frame.Program.Appearance.Materials;
            var identities = new HashSet<string>(comparer: StringComparer.Ordinal);
            var fallback = frame.ShadeDefault;

            for (var i = 0; (i < materials.Count); i++) {
                if (!materials[i].IsGlass && ((materials[i].Shade ?? fallback) is { } shade)) {
                    identities.Add(item: shade.Identity);
                }
            }
            for (var i = 0; (i < frame.MeshDraws.Count); i++) {
                var draw = frame.MeshDraws[i];

                if (draw.Glass) { continue; }
                if (draw.MaterialIndices is { } indices) {
                    for (var j = 0; (j < indices.Count); j++) {
                        var m = indices[j];
                        if ((((uint)m) < ((uint)materials.Count)) && materials[m].IsGlass && ((materials[m].Shade ?? fallback) is { } shade)) {
                            identities.Add(item: shade.Identity);
                        }
                    }
                } else if ((((uint)draw.Material) < ((uint)materials.Count)) && materials[draw.Material].IsGlass && ((materials[draw.Material].Shade ?? fallback) is { } shade)) {
                    identities.Add(item: shade.Identity);
                }
            }
            for (var v = 0; (v < m_shadeViewBindings.Length); v++) {
                if (m_shadeViewBindings[v] is not { } bindings) { continue; }
                for (var i = 0; (i < bindings.ByMaterial.Count); i++) {
                    if ((((uint)i) >= ((uint)materials.Count)) || !materials[i].IsGlass) {
                        identities.Add(item: bindings.ByMaterial[i].Identity);
                    }
                }
            }
            m_opaqueSelection = FilterShadeSelection(ready: ready, kernel: kernel, identities: identities);
            m_opaqueSelectionKey = key;
        }
        return m_opaqueSelection;
    }

    private static SdfShadePipelines[] FilterShadeSelection(SdfShadePipelines[] ready, SdfKernel kernel, IReadOnlySet<string> identities) {
        var count = 0;
        for (var i = 0; (i < ready.Length); i++) {
            var unit = ready[i];
            if (!unit.Holds(kernel: kernel)) { continue; }
            var programs = unit.Request.Programs;
            for (var j = 0; (j < programs.Count); j++) {
                if (identities.Contains(item: programs[j].Identity)) {
                    count++;
                    break;
                }
            }
        }
        if (count == 0) { return []; }
        var filtered = new SdfShadePipelines[count];
        var cursor = 0;
        for (var i = 0; (i < ready.Length); i++) {
            var unit = ready[i];
            if (!unit.Holds(kernel: kernel)) { continue; }
            var programs = unit.Request.Programs;
            for (var j = 0; (j < programs.Count); j++) {
                if (identities.Contains(item: programs[j].Identity)) {
                    filtered[cursor++] = unit;
                    break;
                }
            }
        }
        return filtered;
    }

    internal SdfShadePipelines[] GlassShadeSelection(SdfFrame frame, SdfShadePipelines[] ready) {
        if (ready.Length == 0) { return ready; }

        // One selection serves every view of the frame, so it holds every program any view's glass runs.
        var hostGlass = HostGlassRevision(frame: frame);
        var key = (frame.Program.Appearance, frame.ShadeDefault, m_shadeViewRevision, hostGlass, ready);

        if (m_glassSelectionKey != key) {
            var identities = GlassShadeIdentitiesCached(frame: frame, hostGlass: hostGlass);

            m_glassSelection = FilterShadeSelection(ready: ready, kernel: SdfKernel.Glass, identities: identities);
            m_glassSelectionKey = key;
        }
        return m_glassSelection;
    }

    private IReadOnlySet<string> GlassShadeIdentitiesCached(SdfFrame frame, long hostGlass) {
        var key = (frame.Program.Appearance, frame.ShadeDefault, m_shadeViewRevision, hostGlass);

        if (m_glassAllIdentitiesKey != key) {
            m_glassAllIdentities = GlassShadeIdentities(frame: frame, views: m_shadeViewBindings);
            m_glassAllIdentitiesKey = key;
        }
        return m_glassAllIdentities;
    }

    // The identities of the programs a frame's glass runs: its palette's glass materials' (or the default's, which a
    // glass material without one inherits), the host glass draws' own materials', and those each view's own bindings
    // give their glass. Never null.
    internal IReadOnlySet<string> GlassShadeIdentities(SdfFrame frame, IReadOnlyList<SdfViewShade.Bindings?> views) {
        _ = UpdateGlassMaterials(frame: frame);
        HashSet<string>? identities = null;

        for (var i = 0; (i < views.Count); i++) {
            if (views[i] is not { } bindings) { continue; }
            identities ??= new HashSet<string>(collection: m_glassBaseIdentities, comparer: StringComparer.Ordinal);
            foreach (var shade in GlassProgramsOf(bindings: bindings)) { identities.Add(item: shade.Identity); }
        }
        return (identities ?? m_glassBaseIdentities);
    }
    // True when every programmed glass material in the scene resolves to the one specialized pipeline in `selection`;
    // unprogrammed physical glass and non-glass tile pixels already take their default paths inside that pipeline, so no
    // interface stack can mix two programs or require the interpreter dispatch.
    internal bool GlassSingleShade(SdfFrame frame, IReadOnlyList<SdfShadePipelines> selection) {
        if (selection.Count != 1) { return false; }
        var identities = GlassShadeIdentitiesCached(frame: frame, hostGlass: HostGlassRevision(frame: frame));

        return ((identities.Count == 1) && selection[0].Holds(kernel: SdfKernel.Glass) && selection[0].Request.Programs.Any(predicate: program => identities.Contains(item: program.Identity)));
    }
    internal void InvalidateShadeSelection() => m_programRevision++;
    // Readiness is presentation data in the ring-uploaded material rows, never in the authored program's words: a word a
    // material, one bit a kernel its program's published unit holds (SdfShadeKernels.ReadyOf). Together with the frame's
    // pinned pipeline selection it partitions the interpreter and straight-line writes kernel by kernel.
    private static bool UnitOmitsBinnedPaints(SdfShadePipelines unit) =>
        (unit.Request.OmitPaints && ((unit.Ready & SdfShadeHlsl.ReadyViewsBinned) != 0u));

    // Identities of shade programs currently bound to at least one non-glass material carrying paints (palette,
    // default or per-view override), so only those programs retain sdfApplyPaints in their specialized binned kernel.
    internal HashSet<string> PaintedShadeIdentities(SdfFrame frame) {
        var key = (frame.Program.Appearance, frame.ShadeDefault, m_shadeViewRevision);
        if (m_paintedIdentitiesKey == key) { return m_paintedIdentities; }

        var result = new HashSet<string>(comparer: StringComparer.Ordinal);
        var materials = frame.Program.Appearance.Materials;
        var fallback = frame.ShadeDefault;
        for (var i = 0; (i < materials.Count); i++) {
            if (materials[i].IsGlass || (materials[i].Paints is not { Count: > 0 })) { continue; }
            if ((materials[i].Shade ?? fallback) is { } shade) { result.Add(item: shade.Identity); }
        }
        foreach (var (bindings, _) in m_shadeViewTables) {
            var limit = Math.Min(val1: bindings.ByMaterial.Count, val2: materials.Count);
            for (var i = 0; (i < limit); i++) {
                if (!materials[i].IsGlass && (materials[i].Paints is { Count: > 0 })) {
                    result.Add(item: bindings.ByMaterial[i].Identity);
                }
            }
        }
        m_paintedIdentitiesKey = key;
        m_paintedIdentities = result;
        return result;
    }

    private static bool HasLegacyLayers(SdfMaterial material) =>
        ((material.Inset is not null) || (material.Weathering is not null) || (material.Flow is not null));

    // Identities of shade programs currently bound to at least one opaque material carrying legacy procedural layers
    // (inset, weathering or flow); single-program units without a surface phase omit those evaluators otherwise.
    internal HashSet<string> LayeredShadeIdentities(SdfFrame frame) {
        var key = (frame.Program.Appearance, frame.ShadeDefault, m_shadeViewRevision);
        if (m_layeredIdentitiesKey == key) { return m_layeredIdentities; }

        var result = new HashSet<string>(comparer: StringComparer.Ordinal);
        var materials = frame.Program.Appearance.Materials;
        var fallback = frame.ShadeDefault;
        for (var i = 0; (i < materials.Count); i++) {
            if (materials[i].IsGlass || !HasLegacyLayers(material: materials[i])) { continue; }
            if ((materials[i].Shade ?? fallback) is { } shade) { result.Add(item: shade.Identity); }
        }
        foreach (var (bindings, _) in m_shadeViewTables) {
            var limit = Math.Min(val1: bindings.ByMaterial.Count, val2: materials.Count);
            for (var i = 0; (i < limit); i++) {
                if (!materials[i].IsGlass && HasLegacyLayers(material: materials[i])) {
                    result.Add(item: bindings.ByMaterial[i].Identity);
                }
            }
        }
        m_layeredIdentitiesKey = key;
        m_layeredIdentities = result;
        return result;
    }

    // Whether any opaque material without a shade program (palette or default) carries paints or procedural layers
    // (inset, weathering, flow); when false in final mode, plain binned tiles dispatch ViewsShadePlainFinal.
    internal bool HasLayeredPlainMaterial(SdfFrame frame) {
        var key = (frame.Program.Appearance, frame.ShadeDefault);
        if (m_paintedPlainKey == key) { return m_paintedPlain; }

        var found = false;
        if (frame.ShadeDefault is null) {
            var materials = frame.Program.Appearance.Materials;
            for (var i = 0; (i < materials.Count); i++) {
                var m = materials[i];
                if (!m.IsGlass && (m.Shade is null) && ((m.Paints is { Count: > 0 }) || HasLegacyLayers(material: m))) {
                    found = true;
                    break;
                }
            }
        }
        m_paintedPlainKey = key;
        m_paintedPlain = found;
        return found;
    }

    // Whether any opaque material (palette or view override) has paints and binds a single-program binned unit that
    // compiled with SDF_SHADE_OMIT_PAINTS, requiring the interpreter on the compacted fallback bin.
    internal bool HasPaintedBinnedFallback(SdfFrame frame, SdfShadePipelines[] ready) {
        if (ready.Length == 0) { return false; }
        var key = (frame.Program.Appearance, frame.ShadeDefault, m_shadeViewRevision, ready);
        if (m_paintedFallbackKey == key) { return m_paintedFallback; }

        var omit = new HashSet<string>(comparer: StringComparer.Ordinal);
        foreach (var unit in ready) {
            if (UnitOmitsBinnedPaints(unit: unit)) { omit.Add(item: unit.Request.Programs[0].Identity); }
        }
        var found = false;
        if (omit.Count > 0) {
            var materials = frame.Program.Appearance.Materials;
            var fallback = frame.ShadeDefault;
            for (var i = 0; (i < materials.Count); i++) {
                if (materials[i].IsGlass || (materials[i].Paints is not { Count: > 0 })) { continue; }
                if (((materials[i].Shade ?? fallback) is { } shade) && omit.Contains(item: shade.Identity)) {
                    found = true;
                    break;
                }
            }
            if (!found) {
                foreach (var (bindings, _) in m_shadeViewTables) {
                    var limit = Math.Min(val1: bindings.ByMaterial.Count, val2: materials.Count);
                    for (var i = 0; (i < limit); i++) {
                        if (!materials[i].IsGlass && (materials[i].Paints is { Count: > 0 }) && omit.Contains(item: bindings.ByMaterial[i].Identity)) {
                            found = true;
                            break;
                        }
                    }
                    if (found) { break; }
                }
            }
        }
        m_paintedFallbackKey = key;
        m_paintedFallback = found;
        return found;
    }

    internal void PublishShadeSelection(SdfFrame frame, SdfShadePipelines[] selection) {
        if (m_shadePublished == (frame.Program, selection)) { return; }
        m_shadePublished = (frame.Program, selection);
        var ready = new Dictionary<string, uint>(capacity: selection.Length, comparer: StringComparer.Ordinal);
        var omitPaints = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var unit in selection) {
            var omits = UnitOmitsBinnedPaints(unit: unit);
            foreach (var program in unit.Request.Programs) {
                ready[program.Identity] = unit.Ready;
                if (omits) { omitPaints.Add(item: program.Identity); }
            }
        }
        uint ReadyOf(string identity) => (ready.TryGetValue(key: identity, value: out var bits) ? bits : 0u);
        // Bit 0x100 tells the GPU interpreter/filter that the default single-program binned unit omits paints, so
        // unshaded painted materials route to the compacted fallback bin instead of being dropped.
        m_shadeDefaultReady = ((frame.ShadeDefault is { } fallback)
            ? (ReadyOf(identity: fallback.Identity) | (omitPaints.Contains(item: fallback.Identity) ? 0x100u : 0u))
            : 0u);
        var materialFirst = frame.Program.FieldWords[SdfProgram.ProgramMaterialOffsetLane];
        Span<uint> flag = stackalloc uint[1];
        var materials = frame.Program.Appearance.Materials;

        for (var i = 0; (i < materials.Count); i++) {
            var bits = ((materials[i].Shade is { } shade) ? ReadyOf(identity: shade.Identity) : 0u);
            if ((materials[i].Paints is { Count: > 0 }) && (materials[i].Shade is { } paintedShade) && omitPaints.Contains(item: paintedShade.Identity)) {
                bits &= ~SdfShadeHlsl.ReadyViewsBinned;
            }
            flag[0] = bits;
            var offset = checked(((((((int)materialFirst) + (i * SdfAppearance.MaterialVectorsPerEntry)) + 33) * 16) + 8));

            _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: flag), offset: offset);
        }
        // A view's own table carries the same readiness word in each binding's second vector.
        foreach (var (bindings, first) in m_shadeViewTables) {
            for (var i = 0; (i < bindings.ByMaterial.Count); i++) {
                var identity = bindings.ByMaterial[i].Identity;
                var bits = ReadyOf(identity: identity);
                if ((i < materials.Count) && (materials[i].Paints is { Count: > 0 }) && omitPaints.Contains(item: identity)) {
                    bits &= ~SdfShadeHlsl.ReadyViewsBinned;
                }
                flag[0] = bits;
                _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: flag), offset: checked(((((((int)first) + (2 * i)) + 1) * 16) + 8)));
            }
        }
    }
    // The same host bounds used to stage and cull meshes determine which programs the first compile wave serves.
    internal HashSet<string> VisibleShadePrograms(SdfFrame frame) {
        var result = new HashSet<string>(comparer: StringComparer.Ordinal);
        var materials = frame.Program.Appearance.Materials;
        var draws = frame.DrawRows;

        for (var row = 0; (row < draws.Count); row++) {
            var draw = draws[row];
            // A draw whose mesh has not landed yet has no box: count it visible, so its programs are not starved.
            if ((draw.Mesh is not null)
                && SdfMeshBox.TryOf(box: out var box, draw: in draw, transforms: m_motionTransforms)
                && !frame.DisplayDemand.Observers.Any(predicate: view => box.MaySee(camera: view.Camera, far: view.FarDistance, margin: SdfMeshBox.ViewMargin))) { continue; }
            if (draw.MaterialIndices is { } indices) {
                foreach (var material in indices) { Add(material: material); }
            } else { Add(material: draw.Material); }
        }
        // A world default is used by every inherited material, including geometry still landing at boot.
        if (frame.ShadeDefault is { } fallback) { result.Add(item: fallback.Identity); }
        // A view that binds its materials a program of its own shows every surface it draws in one of them.
        foreach (var (bindings, _) in m_shadeViewTables) {
            foreach (var program in bindings.Programs) { result.Add(item: program.Identity); }
        }
        return result;

        void Add(int material) {
            if ((((uint)material) < ((uint)materials.Count)) && ((materials[material].Shade ?? frame.ShadeDefault) is { } program)) {
                result.Add(item: program.Identity);
            }
        }
    }

    // The shading tail, after the program's last word in the ring-uploaded program region: the default's code and
    // parameters, then each program a view binds that the palette does not pack, then each distinct binding table of the
    // frame's views, two vectors a material (SdfAppearance.WriteShadeBinding), which a view's pass block names
    // (SdfWorldPackage.ShadeView), then the gloss tables, one vector a material (SdfShadeGlossTable): the default's where
    // a world default shades a material without a program, then each binding table's, which a view's pass block names
    // (SdfWorldPackage.ShadeGloss). Neither code nor tables enter the field's words or its bake identity.
    //
    // Invariant: a view's pass block names a binding table exactly when the frame binds the view's materials a program of
    // its own, and that table holds the bindings the view's frame derives (SdfFrame.ShadeBindingsOf); it names a gloss
    // table exactly when the program each material wears in the view differs from its own, and that table holds each
    // material's envelope under the program it wears. This door is the only writer of the tail and of the views' table
    // vectors (ShadeViewOf and ShadeGlossOf read them), and it repacks whenever the program, the default or any view's
    // bindings changed, so a stale table is never named.
    // The vector an emitter's program's binding stands at in the shading tail, or zero for an emitter that shades with
    // the engine's response.
    internal uint ParticleShadeBindingOf(SdfParticleEmitter emitter) =>
        (((emitter.Program is { } program) && m_particleShadeBindings.TryGetValue(key: program, value: out var at)) ? at : 0u);
    private void PackShadePrograms(SdfFrame frame) {
        if (ReferenceEquals(objA: m_shadeDefault, objB: frame.ShadeDefault) && ReferenceEquals(objA: m_shadeDefaultProgram, objB: frame.Program) && frame.ShadeBindingsStand(held: m_shadeViewBindings) && frame.ParticleProgramsStand(held: m_shadeParticlePrograms)) { return; }

        var views = frame.Views.Count;
        var held = frame.ShadeBindings();
        var firsts = new uint[views];
        var programFirsts = new Dictionary<SdfShadeProgram, uint>(comparer: ReferenceEqualityComparer.Instance);
        var tables = new List<(SdfViewShade.Bindings Bindings, uint First)>();
        var first = checked((uint)(frame.Program.WordCount / 4));
        var cursor = checked((first + ((uint)(ShadeWords(shade: frame.ShadeDefault) / 4))));

        for (var view = 0; (view < views); view++) {
            if (held[view] is not { } bindings) { continue; }
            foreach (var program in bindings.Programs) {
                if (programFirsts.TryAdd(key: program, value: cursor)) { cursor = checked((cursor + ((uint)(ShadeWords(shade: program) / 4)))); }
            }
        }
        var particlePrograms = frame.ParticlePrograms.ToArray();

        foreach (var program in particlePrograms) {
            if (programFirsts.TryAdd(key: program, value: cursor)) { cursor = checked((cursor + ((uint)(ShadeWords(shade: program) / 4)))); }
        }
        for (var view = 0; (view < views); view++) {
            if (held[view] is not { } bindings) { continue; }
            var index = tables.FindIndex(match: t => ReferenceEquals(objA: t.Bindings, objB: bindings));

            if (index < 0) {
                index = tables.Count;
                tables.Add(item: (bindings, cursor));
                cursor = checked((cursor + ((uint)(2 * bindings.ByMaterial.Count))));
            }
            firsts[view] = tables[index].First;
        }
        // The gloss tables: a vector a material, each its glossiest point under the program the view binds it, so the
        // passes that decide before views how glossy a pixel is read the view's own (SdfWorldPackage.ShadeGloss). A view
        // without bindings of its own reads its materials' rows (row 23), unless a world default shades a material
        // without a program, whose envelope its row cannot carry: those views read the default's table.
        var glosses = new uint[views];
        var glossTables = new List<(SdfShadeGlossTable Table, uint First)>();
        var appearance = frame.Program.Appearance;
        var worldGloss = appearance.GlossUnder(fallback: frame.ShadeDefault);
        var worldGlossFirst = 0u;

        if (!ReferenceEquals(objA: worldGloss, objB: appearance.Gloss)) {
            worldGlossFirst = cursor;
            glossTables.Add(item: (worldGloss, cursor));
            cursor = checked((cursor + ((uint)worldGloss.Materials.Count)));
        }
        foreach (var (bindings, _) in tables) {
            glossTables.Add(item: (bindings.Gloss, cursor));
            cursor = checked((cursor + ((uint)bindings.Gloss.Materials.Count)));
        }
        for (var view = 0; (view < views); view++) {
            glosses[view] = ((held[view] is { } bindings) ? glossTables.Find(match: t => ReferenceEquals(objA: t.Table, objB: bindings.Gloss)).First : worldGlossFirst);
        }
        // Each particle program's binding, two vectors, which its emitters name.
        m_particleShadeBindings.Clear();
        foreach (var program in particlePrograms) {
            m_particleShadeBindings[program] = cursor;
            cursor = checked((cursor + ((uint)(SdfAppearance.ShadeBindingWords / 4))));
        }

        var tailWords = checked((int)((cursor - first) * 4));

        EnsureProgramCapacity(program: frame.Program, tailWords: tailWords);
        if (frame.ShadeDefault is { } shade) { WriteShadeProgram(first: first, program: shade); }
        foreach (var (program, at) in programFirsts) { WriteShadeProgram(first: at, program: program); }
        foreach (var (bindings, at) in tables) {
            var materials = frame.Program.Appearance.Materials;
            var words = new uint[(bindings.ByMaterial.Count * SdfAppearance.ShadeBindingWords)];

            for (var material = 0; (material < bindings.ByMaterial.Count); material++) {
                var program = bindings.ByMaterial[material];

                SdfAppearance.WriteShadeBinding(destination: words.AsSpan(length: SdfAppearance.ShadeBindingWords, start: (material * SdfAppearance.ShadeBindingWords)),
                    first: programFirsts[program], program: program, baseWrap: materials[material].Wrap);
            }
            _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: words.AsSpan()), offset: checked((((int)at) * 16)));
        }
        foreach (var (table, at) in glossTables) {
            var words = new uint[(table.Materials.Count * 4)];

            table.Write(destination: words);
            _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: words.AsSpan()), offset: checked((((int)at) * 16)));
        }
        if (m_particleShadeBindings.Count > 0) {
            var binding = new uint[SdfAppearance.ShadeBindingWords];

            foreach (var (program, at) in m_particleShadeBindings) {
                SdfAppearance.WriteShadeBinding(destination: binding, first: programFirsts[program], program: program, baseWrap: 0f);
                _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: binding.AsSpan()), offset: checked((((int)at) * 16)));
            }
        }
        m_shadeParticlePrograms = particlePrograms;
        m_particleShadeRevision++;
        m_shadeDefault = frame.ShadeDefault;
        m_shadeDefaultProgram = frame.Program;
        m_shadeDefaultFirst = first;
        m_shadeTailWords = tailWords;
        m_shadeViewBindings = held;
        m_shadeViewFirsts = firsts;
        m_shadeGlossFirsts = glosses;
        m_shadeViewTables = [.. tables];
        m_shadeViewRevision++;
        m_glassViewPrograms.Clear();
        // The selection's readiness rows are written again over the fresh tables.
        m_shadePublished = null;
        m_programRevision++;
    }
    private void WriteShadeProgram(SdfShadeProgram program, uint first) {
        _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: program.Words), offset: checked((((int)first) * 16)));
        _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: program.ParameterWords), offset: checked(((((int)first) * 16) + (program.Words.Length * 4))));
    }
}
