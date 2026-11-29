using System.Runtime.InteropServices;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    private SdfShadeProgram? m_shadeDefault;
    private SdfProgram? m_shadeDefaultProgram;
    private uint m_shadeDefaultFirst;
    private bool m_shadeDefaultReady;
    private (SdfProgram Program, SdfShadePipelines[] Selection)? m_shadePublished;
    private (SdfAppearance Appearance, SdfShadeProgram? Default, SdfShadePipelines[] Ready)? m_glassSelectionKey;
    private SdfShadePipelines[] m_glassSelection = [];
    private IReadOnlyList<SdfMeshDraw>? m_hostDraws;
    private long m_hostDrawRevision;
    private bool m_hostSuppliesGlass;

    // Baked glass groups contain only glass shapes (SdfProgram.IsGlassRange). An explicit host draw can mark any
    // triangle palette as glass, so it keeps the full selection. Both paths still interpret mixed interface stacks.
    internal SdfShadePipelines[] GlassShadeSelection(SdfFrame frame, SdfShadePipelines[] ready) {
        if (ready.Length == 0) { return ready; }
        if (!ReferenceEquals(m_hostDraws, frame.MeshDraws) || m_hostDrawRevision != frame.MeshDrawsRevision) {
            m_hostDraws = frame.MeshDraws;
            m_hostDrawRevision = frame.MeshDrawsRevision;
            m_hostSuppliesGlass = false;
            for (var i = 0; i < m_hostDraws.Count; i++) {
                if (m_hostDraws[i].Glass) { m_hostSuppliesGlass = true; break; }
            }
        }
        if (m_hostSuppliesGlass) { return ready; }

        var key = (frame.Program.Appearance, frame.ShadeDefault, ready);
        if (m_glassSelectionKey != key) {
            var identities = new HashSet<string>(StringComparer.Ordinal);
            foreach (var material in frame.Program.Appearance.Materials) {
                if (material.IsGlass && (material.Shade ?? frame.ShadeDefault) is { } shade) { identities.Add(shade.Identity); }
            }
            m_glassSelection = Array.FindAll(ready, unit => identities.Contains(unit.Request.Programs[0].Identity));
            m_glassSelectionKey = key;
        }
        return m_glassSelection;
    }

    internal void InvalidateShadeSelection() => m_programRevision++;

    // Readiness is presentation data in the ring-uploaded material rows, never in the authored program's words.
    // Together with the frame's pinned pipeline selection it partitions the interpreter and straight-line writes.
    internal void PublishShadeSelection(SdfFrame frame, SdfShadePipelines[] selection) {
        if (m_shadePublished == (frame.Program, selection)) { return; }
        m_shadePublished = (frame.Program, selection);
        var ready = selection.Select(p => p.Request.Programs[0].Identity).ToHashSet(StringComparer.Ordinal);
        m_shadeDefaultReady = frame.ShadeDefault is { } fallback && ready.Contains(fallback.Identity);
        var materialFirst = frame.Program.FieldWords[SdfProgram.ProgramMaterialOffsetLane];
        Span<uint> flag = stackalloc uint[1];
        var materials = frame.Program.Appearance.Materials;
        for (var i = 0; i < materials.Count; i++) {
            flag[0] = materials[i].Shade is { } shade && ready.Contains(shade.Identity) ? 1u : 0u;
            var offset = checked(((int)materialFirst + i * SdfAppearance.MaterialVectorsPerEntry + 33) * 16 + 8);
            _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(flag), offset: offset);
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
        return result;

        void Add(int material) {
            if ((uint)material < (uint)materials.Count && (materials[material].Shade ?? frame.ShadeDefault) is { } program) {
                result.Add(program.Identity);
            }
        }
    }

    // Defaults share the ring-uploaded appearance allocation, after its last word. All readers receive owned ranges.
    // Neither their code nor their parameters enter the field's words or its bake identity.
    private void PackShadeDefault(SdfFrame frame) {
        if (ReferenceEquals(m_shadeDefault, frame.ShadeDefault) && ReferenceEquals(m_shadeDefaultProgram, frame.Program)) { return; }
        var first = checked((uint)(frame.Program.WordCount / 4));
        if (frame.ShadeDefault is { } shade) {
            EnsureProgramCapacity(program: frame.Program, shade: shade);
            _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(shade.Words), offset: checked((int)first * 16));
            _ = m_programRegion.Write(bytes: MemoryMarshal.AsBytes(shade.ParameterWords), offset: checked((int)first * 16 + shade.Words.Length * 4));
        }
        m_shadeDefault = frame.ShadeDefault;
        m_shadeDefaultProgram = frame.Program;
        m_shadeDefaultFirst = first;
        m_programRevision++;
    }
}
