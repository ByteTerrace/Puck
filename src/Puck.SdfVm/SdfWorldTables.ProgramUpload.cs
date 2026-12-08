using System.Numerics;

using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    /// <summary>Re-uploads the scene program (the host's <c>ProgramChanged</c> path — e.g. a rebuilt overworld scene).
    /// The program region and instance capacity grow on demand without waiting for the device. Persistent images,
    /// screen bindings and pipelines remain in place. Palette-value edits keep geometry signatures; the surface pass's
    /// material reads (wrap and glossiest point) and shadow density separately invalidate their consuming passes.
    /// Material reassignment or any other field/layout change invalidates them.</summary>
    /// <param name="program">The scene program to upload.</param>
    /// <param name="delta">The words <paramref name="program"/> differs in from the program it was built after, or
    /// <see langword="null"/>: when that program is the one the tables hold, only those words are copied, and otherwise
    /// the program's words are compared with what the tables hold.</param>
    /// <exception cref="ArgumentException">The program contains an opcode not declared by <see cref="SdfOp"/>.</exception>
    public void UploadProgram(SdfProgram program, SdfProgramDelta? delta = null) {
        ArgumentNullException.ThrowIfNull(program);
        program.ValidateIsa();
        var geometryChanged = true;
        var programChanged = true;

        if (m_liveProgram is { } previous) {
            geometryChanged = !SameProgramGeometry(current: program, previous: previous);
            programChanged = (geometryChanged || !previous.ShadingWords.SequenceEqual(other: program.ShadingWords));
        }

        EnsureDynamicTransformCapacity(count: program.RequiredDynamicTransformCapacity);

        // The program words go through their region like every other table, so a frame in flight keeps reading the words
        // its slot was sent. The region keeps room for the shading tail the tables last packed after it.
        EnsureProgramCapacity(program: program, tailWords: m_shadeTailWords);

        if (
            (delta is { } known) &&
            ReferenceEquals(objA: known.To, objB: program) &&
            known.LeadsFrom(program: m_liveProgram)
        ) {
            _ = m_programRegion.WriteRuns(
                head: program.FieldWords,
                runs: known.Runs,
                tail: program.ShadingWords
            );
        } else {
            WriteProgramWords(program: program);
        }
        m_liveInstanceMaskWordCount = program.InstanceMaskWordCount;
        SdfProgram.Exchange(held: ref m_liveProgram, next: program);
        // Each resident slot's row takes the new program's declaration of its screen, keeping the range its last frame
        // sized (PackScreenReaches); a SetScreenSurface made before the next produced frame patches the row again.
        WriteResidentSurfaces();
        m_surfaceMaterialSignature = SurfaceMaterialSignatureOf(program: program);
        m_shadowDensitySignature = ShadowDensitySignatureOf(program: program);
        m_requiredDynamicTransformCapacity = program.RequiredDynamicTransformCapacity;
        if (programChanged) { m_programRevision++; }
        if (geometryChanged) {
            m_programGeometryRevision++;
            // Changed instructions or bindings may give any slot the program reads another owner, which no journal
            // proves absent (a producer may assign its slots anew, or seat a new owner on a departed one's pose), so the
            // program's slots start a new history: their previous rows are seeded and the draws riding them cut. The
            // rows past them (rigid copies' roots, which no program names) keep theirs; a copy seated on another root
            // carries another identity, which cuts its draws' history itself (SdfMeshHistory.Observe).
            var slots = program.RequiredDynamicTransformCapacity;

            if (slots > 0) {
                m_reseatedTransforms.Add(length: slots, start: 0);
                m_programSlotCut = Math.Max(val1: m_programSlotCut, val2: slots);
            }
        }
        ReconfigureWork();
    }

    // The hash of what the surface pass reads of each material's row, in table order: its wrap, which decides which pixels
    // past a light's terminator query the cascades (sdfMaterialShadowDemand in passes/sdf-surface-stage.hlsli), and its
    // glossiest point (row 23, SdfAppearance.Gloss), which decides whether the rate survey keeps a tile at full rate
    // (sdfViewsRateSurveyBegin in passes/sdf-views-rate.hlsli).
    private static ulong SurfaceMaterialSignatureOf(SdfProgram program) {
        var hash = ProbeHash.Create();

        foreach (var material in program.Appearance.Materials) {
            hash.AddBits(value: material.Wrap);
            hash.AddBits(value: (material.Shade?.Demand.Cosine(baseWrap: material.Wrap) ?? -material.Wrap));
        }
        hash.Add(value: program.Appearance.Gloss.Signature);

        return hash.Value;
    }
    // Cascades read each glass's extinction (its density and the colour it casts, material row 25); the surface pass reads
    // their optical terms. Palette-only uploads must invalidate both.
    private static ulong ShadowDensitySignatureOf(SdfProgram program) {
        var hash = ProbeHash.Create();

        foreach (var material in program.Appearance.Materials) {
            hash.AddBits(value: (material.Glass?.ShadowDensity ?? 0f));
            hash.AddBits(value: (material.Glass?.ShadowColorExtinction(tint: material.Albedo) ?? Vector3.Zero));
        }
        return hash.Value;
    }
    // Paint and material values do not change geometry. Wrap and density have separate pass signatures.
    // The field's exact words retain every instruction material ID, compiled-part binding, shape/instance flag, bound and
    // auxiliary table; a reordered palette is not inferred. Programs that share a field share those words, so only a
    // field rebuild compares them.
    private static bool SameProgramGeometry(SdfProgram previous, SdfProgram current) =>
        ((previous.ShadingWords.Length == current.ShadingWords.Length) &&
        previous.Appearance.ScreenSurfaces.SequenceEqual(second: current.Appearance.ScreenSurfaces) &&
        (current.SharesField(other: previous) || current.FieldWords.SequenceEqual(other: previous.FieldWords)));
}
