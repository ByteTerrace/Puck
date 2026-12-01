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
    private uint[] m_shadeViewFirsts = [];
    private (SdfViewShade.Bindings Bindings, uint First)[] m_shadeViewTables = [];
    private long m_shadeViewRevision;
    private (SdfProgram Program, SdfShadePipelines[] Selection)? m_shadePublished;
    private (SdfAppearance Appearance, SdfShadeProgram? Default, long Views, SdfShadePipelines[] Ready)? m_glassSelectionKey;
    private SdfShadePipelines[] m_glassSelection = [];
    private bool m_glassSingleShade;
    private (SdfAppearance Appearance, SdfShadeProgram? Default)? m_glassProgramsKey;
    private SdfShadeProgram[] m_glassPrograms = [];
    private IReadOnlyList<SdfMeshDraw>? m_hostDraws;
    private long m_hostDrawRevision;
    private bool m_hostSuppliesGlass;

    private bool CheckHostSuppliesGlass(SdfFrame frame) {
        if (!ReferenceEquals(m_hostDraws, frame.MeshDraws) || m_hostDrawRevision != frame.MeshDrawsRevision) {
            m_hostDraws = frame.MeshDraws;
            m_hostDrawRevision = frame.MeshDrawsRevision;
            m_hostSuppliesGlass = false;
            for (var i = 0; i < m_hostDraws.Count; i++) {
                if (m_hostDraws[i].Glass) { m_hostSuppliesGlass = true; break; }
            }
        }
        return m_hostSuppliesGlass;
    }

    // The distinct shade programs a view's glass materials run (null when explicit host glass draws can reference any
    // palette row, leaving the caller to price the full list the view runs): the view's own bindings' where it binds its
    // materials a program of its own.
    internal IReadOnlyList<SdfShadeProgram>? GlassShadePrograms(SdfFrame frame, int view) {
        if (CheckHostSuppliesGlass(frame: frame)) { return null; }
        if (frame.ShadeBindingsOf(view: view) is { } bindings) { return bindings.GlassPrograms; }
        var key = (frame.Program.Appearance, frame.ShadeDefault);
        if (m_glassProgramsKey != key) {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<SdfShadeProgram>();
            foreach (var material in frame.Program.Appearance.Materials) {
                if (material.IsGlass && (material.Shade ?? frame.ShadeDefault) is { } shade && seen.Add(shade.Identity)) {
                    list.Add(shade);
                }
            }
            m_glassPrograms = [.. list];
            m_glassProgramsKey = key;
        }
        return m_glassPrograms;
    }

    // Baked glass groups contain only glass shapes (SdfProgram.IsGlassRange). An explicit host draw can mark any
    // triangle palette as glass, so it keeps the full selection. Both paths still interpret mixed interface stacks. A unit
    // built without the glass kernel (its program ran on no glass when it was requested) leaves its glass pixels to the
    // interpreter, as their readiness says.
    internal SdfShadePipelines[] GlassShadeSelection(SdfFrame frame, SdfShadePipelines[] ready) {
        if (ready.Length == 0) { return ready; }
        if (CheckHostSuppliesGlass(frame: frame)) { return Array.FindAll(ready, static unit => unit.Holds(kernel: SdfKernel.Glass)); }

        // One selection serves every view of the frame, so it holds every program any view's glass runs.
        var key = (frame.Program.Appearance, frame.ShadeDefault, m_shadeViewRevision, ready);
        if (m_glassSelectionKey != key) {
            var identities = GlassShadeIdentities(frame: frame, views: m_shadeViewBindings)!;
            m_glassSelection = Array.FindAll(ready, unit => unit.Holds(kernel: SdfKernel.Glass) && identities.Contains(unit.Request.Programs[0].Identity));
            m_glassSingleShade = (identities.Count == 1) && (m_glassSelection.Length == 1);
            m_glassSelectionKey = key;
        }
        return m_glassSelection;
    }
    // The identities of the programs a frame's glass runs: its palette's glass materials' (or the default's, which a glass
    // material without one inherits) and those each view's own bindings give their glass; null where a host-supplied glass
    // draw can name any palette row, so any program may run on glass.
    internal HashSet<string>? GlassShadeIdentities(SdfFrame frame, IReadOnlyList<SdfViewShade.Bindings?> views) {
        if (CheckHostSuppliesGlass(frame: frame)) { return null; }

        var identities = new HashSet<string>(StringComparer.Ordinal);

        foreach (var material in frame.Program.Appearance.Materials) {
            if (material.IsGlass && (material.Shade ?? frame.ShadeDefault) is { } shade) { identities.Add(shade.Identity); }
        }
        foreach (var bindings in views) {
            if (bindings is null) { continue; }
            foreach (var shade in bindings.GlassPrograms) { identities.Add(shade.Identity); }
        }
        return identities;
    }

    // True when every programmed glass material in the scene resolves to the one specialized pipeline in `selection`;
    // unprogrammed physical glass and non-glass tile pixels already take their default paths inside that pipeline, so no
    // interface stack can mix two programs or require the interpreter dispatch.
    internal bool GlassSingleShade(SdfFrame frame, IReadOnlyList<SdfShadePipelines> selection) {
        if ((selection.Count != 1) || CheckHostSuppliesGlass(frame: frame)) { return false; }
        _ = GlassShadeSelection(frame: frame, ready: ((selection as SdfShadePipelines[]) ?? [.. selection]));
        return m_glassSingleShade;
    }

    internal void InvalidateShadeSelection() => m_programRevision++;

    // Readiness is presentation data in the ring-uploaded material rows, never in the authored program's words: a word a
    // material, one bit a kernel its program's published unit holds (SdfShadeKernels.ReadyOf). Together with the frame's
    // pinned pipeline selection it partitions the interpreter and straight-line writes kernel by kernel.
    internal void PublishShadeSelection(SdfFrame frame, SdfShadePipelines[] selection) {
        if (m_shadePublished == (frame.Program, selection)) { return; }
        m_shadePublished = (frame.Program, selection);
        var ready = new Dictionary<string, uint>(capacity: selection.Length, comparer: StringComparer.Ordinal);
        foreach (var unit in selection) { ready[unit.Request.Programs[0].Identity] = unit.Ready; }
        uint ReadyOf(string identity) => (ready.TryGetValue(key: identity, value: out var bits) ? bits : 0u);
        m_shadeDefaultReady = ((frame.ShadeDefault is { } fallback) ? ReadyOf(identity: fallback.Identity) : 0u);
        var materialFirst = frame.Program.FieldWords[SdfProgram.ProgramMaterialOffsetLane];
        Span<uint> flag = stackalloc uint[1];
        var materials = frame.Program.Appearance.Materials;
        for (var i = 0; i < materials.Count; i++) {
            flag[0] = ((materials[i].Shade is { } shade) ? ReadyOf(identity: shade.Identity) : 0u);
            var offset = checked(((int)materialFirst + i * SdfAppearance.MaterialVectorsPerEntry + 33) * 16 + 8);
            _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(flag), offset: offset);
        }
        // A view's own table carries the same readiness word in each binding's second vector.
        foreach (var (bindings, first) in m_shadeViewTables) {
            for (var i = 0; i < bindings.ByMaterial.Count; i++) {
                flag[0] = ReadyOf(identity: bindings.ByMaterial[i].Identity);
                _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(flag), offset: checked((((int)first + (2 * i) + 1) * 16) + 8));
            }
        }
    }

    // The same host bounds used to stage and cull meshes determine which programs the first compile wave serves.
    internal HashSet<string> VisibleShadePrograms(SdfFrame frame) {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var materials = frame.Program.Appearance.Materials;
        var draws = frame.DrawRows;
        for (var row = 0; row < draws.Count; row++) {
            var draw = draws[row];
            // A draw whose mesh has not landed yet has no box: count it visible, so its programs are not starved.
            if (draw.Mesh is not null
                && SdfMeshBox.TryOf(draw: in draw, transforms: m_motionTransforms, box: out var box)
                && !frame.Views.Any(view => box.MaySee(view.Camera, frame.FarDistance, SdfMeshBox.ViewMargin))) { continue; }
            if (draw.MaterialIndices is { } indices) {
                foreach (var material in indices) { Add(material); }
            } else { Add(draw.Material); }
        }
        // A world default is used by every inherited material, including geometry still landing at boot.
        if (frame.ShadeDefault is { } fallback) { result.Add(fallback.Identity); }
        // A view that binds its materials a program of its own shows every surface it draws in one of them.
        foreach (var (bindings, _) in m_shadeViewTables) {
            foreach (var program in bindings.Programs) { result.Add(program.Identity); }
        }
        return result;

        void Add(int material) {
            if ((uint)material < (uint)materials.Count && (materials[material].Shade ?? frame.ShadeDefault) is { } program) {
                result.Add(program.Identity);
            }
        }
    }

    // The shading tail, after the program's last word in the ring-uploaded program region: the default's code and
    // parameters, then each program a view binds that the palette does not pack, then each distinct binding table of the
    // frame's views, two vectors a material (SdfAppearance.WriteShadeBinding), which a view's pass block names
    // (SdfWorldPackage.ShadeView). Neither code nor tables enter the field's words or its bake identity.
    //
    // Invariant: a view's pass block names a table exactly when the frame binds the view's materials a program of its own,
    // and that table holds the bindings the view's frame derives (SdfFrame.ShadeBindingsOf). This door is the only writer of
    // the tail and of the views' table vectors (ShadeViewOf reads them), and it repacks whenever the program, the default
    // or any view's bindings changed, so a stale table is never named.
    private void PackShadePrograms(SdfFrame frame) {
        if (ReferenceEquals(m_shadeDefault, frame.ShadeDefault) && ReferenceEquals(m_shadeDefaultProgram, frame.Program) && frame.ShadeBindingsStand(held: m_shadeViewBindings)) { return; }

        var views = frame.Views.Count;
        var held = frame.ShadeBindings();
        var firsts = new uint[views];
        var programFirsts = new Dictionary<SdfShadeProgram, uint>(comparer: ReferenceEqualityComparer.Instance);
        var tables = new List<(SdfViewShade.Bindings Bindings, uint First)>();
        var first = checked((uint)(frame.Program.WordCount / 4));
        var cursor = checked(first + (uint)(ShadeWords(shade: frame.ShadeDefault) / 4));

        for (var view = 0; (view < views); view++) {
            if (held[view] is not { } bindings) { continue; }
            foreach (var program in bindings.Programs) {
                if (programFirsts.TryAdd(key: program, value: cursor)) { cursor = checked(cursor + (uint)(ShadeWords(shade: program) / 4)); }
            }
        }
        for (var view = 0; (view < views); view++) {
            if (held[view] is not { } bindings) { continue; }
            var index = tables.FindIndex(match: t => ReferenceEquals(objA: t.Bindings, objB: bindings));

            if (index < 0) {
                index = tables.Count;
                tables.Add(item: (bindings, cursor));
                cursor = checked(cursor + (uint)(2 * bindings.ByMaterial.Count));
            }
            firsts[view] = tables[index].First;
        }

        var tailWords = checked((int)((cursor - first) * 4));

        EnsureProgramCapacity(program: frame.Program, tailWords: tailWords);
        if (frame.ShadeDefault is { } shade) { WriteShadeProgram(program: shade, first: first); }
        foreach (var (program, at) in programFirsts) { WriteShadeProgram(program: program, first: at); }
        foreach (var (bindings, at) in tables) {
            var materials = frame.Program.Appearance.Materials;
            var words = new uint[bindings.ByMaterial.Count * SdfAppearance.ShadeBindingWords];

            for (var material = 0; (material < bindings.ByMaterial.Count); material++) {
                var program = bindings.ByMaterial[material];

                SdfAppearance.WriteShadeBinding(destination: words.AsSpan(start: (material * SdfAppearance.ShadeBindingWords), length: SdfAppearance.ShadeBindingWords),
                    first: programFirsts[program], program: program, baseWrap: materials[material].Wrap);
            }
            _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(words.AsSpan()), offset: checked((int)at * 16));
        }
        m_shadeDefault = frame.ShadeDefault;
        m_shadeDefaultProgram = frame.Program;
        m_shadeDefaultFirst = first;
        m_shadeTailWords = tailWords;
        m_shadeViewBindings = held;
        m_shadeViewFirsts = firsts;
        m_shadeViewTables = [.. tables];
        m_shadeViewRevision++;
        // The selection's readiness rows are written again over the fresh tables.
        m_shadePublished = null;
        m_programRevision++;
    }
    private void WriteShadeProgram(SdfShadeProgram program, uint first) {
        _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(program.Words), offset: checked((int)first * 16));
        _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(program.ParameterWords), offset: checked(((int)first * 16) + (program.Words.Length * 4)));
    }
}
