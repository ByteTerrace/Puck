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

    private (SdfProgram Program, SdfShadePipelines[] Selection)? m_shadePublished;
    private (ShadeBindings Bindings, SdfShadePipelines[] Ready)? m_glassSelectionKey;
    private SdfShadePipelines[] m_glassSelection = [];
    private (SdfAppearance Appearance, SdfShadeProgram? Default, long HostGlass)? m_shadeBindingKey;
    private ShadeBindings? m_shadeBindings;

    private IReadOnlyList<SdfMeshDraw>? m_hostDraws;
    private long m_hostDrawRevision;

    private int[] m_hostGlassMaterials = [];
    private readonly HashSet<int> m_hostGlassScratch = [];

    private long m_hostGlassRevision;

    // Derives the sorted distinct material indices carried by host-supplied glass draws (frame.MeshDraws where Glass is
    // true), bumping the host-glass revision only when that set changes. PrepareShade keys on the revision so host glass
    // draws added, removed or remapped trigger specialization updates without reacting to unrelated draw moves.
    private long HostGlassRevision(SdfFrame frame) {
        if (ReferenceEquals(objA: m_hostDraws, objB: frame.MeshDraws) && (m_hostDrawRevision == frame.MeshDrawsRevision)) {
            return m_hostGlassRevision;
        }
        m_hostDraws = frame.MeshDraws;
        m_hostDrawRevision = frame.MeshDrawsRevision;
        var materials = m_hostGlassScratch;
        materials.Clear();

        for (var i = 0; (i < m_hostDraws.Count); i++) {
            var draw = m_hostDraws[i];

            if (!draw.Glass) { continue; }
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
        // Motion changes the draw revision even when every material stays put.
        // Compare the distinct indices before copying or sorting the palette.
        if (materials.Count == m_hostGlassMaterials.Length) {
            var index = 0;
            while (index < m_hostGlassMaterials.Length && materials.Contains(m_hostGlassMaterials[index])) { index++; }
            if (index == m_hostGlassMaterials.Length) { return m_hostGlassRevision; }
        } else {
            m_hostGlassMaterials = materials.Count == 0 ? [] : new int[materials.Count];
        }
        materials.CopyTo(m_hostGlassMaterials);
        Array.Sort(m_hostGlassMaterials);
        return ++m_hostGlassRevision;
    }

    // A host draw can use any palette row, including a glass row on an opaque draw. Visit every row of each
    // distinct binding table once. A unit may omit only what every row reaching any of its arms can omit.
    internal sealed class ShadeBindings(SdfViewShade.Bindings?[] views) {
        internal const string Plain = "plain";
        private const SdfShadeVariant All = SdfShadeVariant.NoPaint | SdfShadeVariant.NoLayers | SdfShadeVariant.NoEmissiveLane;
        private readonly Dictionary<string, SdfShadeVariant> m_variants = new(StringComparer.Ordinal) { [Plain] = All };
        internal SdfViewShade.Bindings?[] Views { get; } = views;
        internal HashSet<string> Glass { get; } = new(StringComparer.Ordinal);
        internal SdfShadeProgram[] BaseGlass = [];
        internal Dictionary<SdfViewShade.Bindings, SdfShadeProgram[]> ViewGlass { get; } = new(ReferenceEqualityComparer.Instance);

        internal SdfShadeProgram[] Collect(SdfFrame frame, SdfViewShade.Bindings? bindings, int[] hostGlass) {
            var materials = frame.Program.Appearance.Materials;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var glass = new List<SdfShadeProgram>();

            for (var index = 0; index < materials.Count; index++) {
                var material = materials[index];
                var program = bindings?.ByMaterial[index] ?? material.Shade ?? frame.ShadeDefault;
                var identity = program?.Identity ?? Plain;
                var variant = m_variants.GetValueOrDefault(identity, All);

                // Paint can already have changed albedo before a program reads the stamp. A surface phase
                // replaces only the procedural layers, even when the view suppresses the material's style.
                if (material.Paints is { Count: > 0 }) { variant &= ~SdfShadeVariant.NoPaint; }
                if ((material.Inset is not null || material.Weathering is not null || material.Flow is not null) &&
                    !(program?.Authors(phase: SdfShadePhase.Surface) ?? false)) { variant &= ~SdfShadeVariant.NoLayers; }
                if (material.EmissiveLane is not null) { variant &= ~SdfShadeVariant.NoEmissiveLane; }
                m_variants[identity] = variant;

                if (program is not null && (material.IsGlass || Array.BinarySearch(hostGlass, index) >= 0) && seen.Add(identity)) {
                    Glass.Add(identity);
                    glass.Add(program);
                }
            }
            return [.. glass];
        }

        internal SdfShadeVariant VariantOf(IReadOnlyList<SdfShadeProgram> programs, SdfShadeVariant view) {
            if (programs.Count == 0) { return view | m_variants[Plain]; }
            var omissions = All;

            for (var index = 0; index < programs.Count; index++) {
                if (!m_variants.TryGetValue(programs[index].Identity, out var allowed)) { return SdfShadeVariant.Full; }
                omissions &= allowed;
            }
            return view | omissions;
        }
    }

    internal ShadeBindings BindingsOf(SdfFrame frame) {
        var key = (frame.Program.Appearance, frame.ShadeDefault, HostGlassRevision(frame: frame));

        if (m_shadeBindingKey == key && m_shadeBindings is { } held && frame.ShadeBindingsStand(held: held.Views)) { return held; }
        var result = new ShadeBindings(views: frame.ShadeBindings());
        result.BaseGlass = result.Collect(frame, null, m_hostGlassMaterials);
        foreach (var bindings in result.Views) {
            if (bindings is null || result.ViewGlass.ContainsKey(bindings)) { continue; }
            result.ViewGlass.Add(bindings, result.Collect(frame, bindings, m_hostGlassMaterials));
        }
        m_shadeBindingKey = key;
        return m_shadeBindings = result;
    }

    internal IReadOnlyList<SdfShadeProgram> GlassShadePrograms(SdfFrame frame, int view) {
        var bindings = BindingsOf(frame);

        return frame.ShadeBindingsOf(view: view) is { } table ? bindings.ViewGlass[table] : bindings.BaseGlass;
    }
    // Baked glass groups contain only glass shapes (SdfProgram.IsGlassRange), and host glass draws contribute their own
    // materials (HostGlassRevision). Both paths still interpret mixed interface stacks. A unit built without the glass
    // kernel (its program ran on no glass when it was requested) leaves its glass pixels to the interpreter, as their
    // readiness says.
    internal SdfShadePipelines[] GlassShadeSelection(SdfFrame frame, SdfShadePipelines[] ready) {
        if (ready.Length == 0) { return ready; }

        // One selection serves every view of the frame, so it holds every program any view's glass runs.
        var bindings = BindingsOf(frame);
        var key = (bindings, ready);

        if (m_glassSelectionKey != key) {
            var identities = bindings.Glass;

            m_glassSelection = Array.FindAll(array: ready, match: unit => ShadesGlass(unit, identities));
            m_glassSelectionKey = key;
        }
        return m_glassSelection;
    }

    // True when every programmed glass material in the scene resolves to the one specialized pipeline in `selection`;
    // unprogrammed physical glass and non-glass tile pixels already take their default paths inside that pipeline, so no
    // interface stack can mix two programs or require the interpreter dispatch.
    internal bool GlassSingleShade(SdfFrame frame, IReadOnlyList<SdfShadePipelines> selection) {
        if (selection.Count != 1) { return false; }
        var identities = BindingsOf(frame).Glass;

        return (identities.Count == 1) && ShadesGlass(selection[0], identities);
    }
    private static bool ShadesGlass(SdfShadePipelines unit, HashSet<string> identities) {
        if (!unit.Holds(kernel: SdfKernel.Glass)) { return false; }
        var programs = unit.Request.Programs;

        for (var index = 0; index < programs.Count; index++) {
            if (identities.Contains(item: programs[index].Identity)) { return true; }
        }
        return false;
    }
    internal void InvalidateShadeSelection() => m_programRevision++;
    // Readiness is presentation data in the ring-uploaded material rows, never in the authored program's words: a word a
    // material, one bit a kernel its program's published unit holds (SdfShadeKernels.ReadyOf). Together with the frame's
    // pinned pipeline selection it partitions the interpreter and straight-line writes kernel by kernel.
    internal void PublishShadeSelection(SdfFrame frame, SdfShadePipelines[] selection) {
        if (m_shadePublished == (frame.Program, selection)) { return; }
        m_shadePublished = (frame.Program, selection);
        var ready = new Dictionary<string, uint>(capacity: selection.Length, comparer: StringComparer.Ordinal);

        foreach (var unit in selection) {
            foreach (var program in unit.Request.Programs) { ready[program.Identity] = unit.Ready; }
        }
        uint ReadyOf(string identity) => (ready.TryGetValue(key: identity, value: out var bits) ? bits : 0u);
        m_shadeDefaultReady = ((frame.ShadeDefault is { } fallback) ? ReadyOf(identity: fallback.Identity) : 0u);
        var materialFirst = frame.Program.FieldWords[SdfProgram.ProgramMaterialOffsetLane];
        Span<uint> flag = stackalloc uint[1];
        var materials = frame.Program.Appearance.Materials;

        for (var i = 0; (i < materials.Count); i++) {
            flag[0] = ((materials[i].Shade is { } shade) ? ReadyOf(identity: shade.Identity) : 0u);
            var offset = checked(((((((int)materialFirst) + (i * SdfAppearance.MaterialVectorsPerEntry)) + 33) * 16) + 8));

            _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: flag), offset: offset);
        }
        // A view's own table carries the same readiness word in each binding's second vector.
        foreach (var (bindings, first) in m_shadeViewTables) {
            for (var i = 0; (i < bindings.ByMaterial.Count); i++) {
                flag[0] = ReadyOf(identity: bindings.ByMaterial[i].Identity);
                _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: flag), offset: checked(((((((int)first) + (2 * i)) + 1) * 16) + 8)));
            }
        }
    }
    // The same host bounds used to stage and cull meshes determine which programs the first compile wave serves.
    internal HashSet<string> VisibleShadePrograms(SdfFrame frame) {
        var result = new HashSet<string>(comparer: StringComparer.Ordinal);
        var materials = frame.Program.Appearance.Materials;
        var draws = frame.DrawRows;
        var demand = frame.DisplayDemand;

        for (var row = 0; (row < draws.Count); row++) {
            var draw = draws[row];
            // A free row, or one naming an empty slot of its group's stride, draws nothing.
            if (draw.Mesh is null) { continue; }
            // A draw whose box the host cannot read (a skinned one) counts visible, so its programs are not starved.
            if (SdfMeshBox.TryOf(box: out var box, draw: in draw, transforms: m_motionTransforms)) {
                var visible = false;

                foreach (var view in demand.Observers) {
                    if (box.MaySee(camera: view.Camera, far: view.FarDistance, margin: SdfMeshBox.ViewMargin)) { visible = true; break; }
                }
                if (!visible) { continue; }
            }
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
        // The selection's readiness rows are written again over the fresh tables.
        m_shadePublished = null;
        m_programRevision++;
    }
    private void WriteShadeProgram(SdfShadeProgram program, uint first) {
        _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: program.Words), offset: checked((((int)first) * 16)));
        _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(span: program.ParameterWords), offset: checked(((((int)first) * 16) + (program.Words.Length * 4))));
    }
}
