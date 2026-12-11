using System.Numerics;

using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    /// <summary>Gets the number of programs the tables have uploaded.</summary>
    public long ProgramUploads { get; private set; }
    /// <summary>Gets the words those uploads wrote on the calling thread: the runs of an upload made by its delta, and
    /// every word of one that compared the whole program with what the tables held.</summary>
    public long ProgramWordsWritten { get; private set; }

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
        Span<long> marks = stackalloc long[(UploadSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        program.ValidateIsa();
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        var geometryChanged = true;
        var programChanged = true;
        // What the program changes of the one held, where its delta leads from that one; read before the held one is
        // exchanged.
        SdfProgramChanges? changes = null;

        _ = delta?.TryChangesFrom(program: m_liveProgram, changes: out changes);
        Puck.Abstractions.Gpu.GpuUploadRuns? runs = null;
        var byDelta = ((delta is { } known) && ReferenceEquals(objA: known.To, objB: program) && known.TryRunsFrom(program: m_liveProgram, runs: out runs));

        // A delta's runs hold every word that differs from the program held, so they answer what changed without reading
        // either program whole on this thread; otherwise the two are compared.
        if (m_liveProgram is { } previous) {
            if (byDelta) {
                geometryChanged = !SameProgramGeometry(current: program, previous: previous, runs: runs);
                programChanged = (runs!.Count > 0);
            } else {
                geometryChanged = !SameProgramGeometry(current: program, previous: previous, runs: null);
                programChanged = (geometryChanged || !previous.ShadingWords.SequenceEqual(other: program.ShadingWords));
            }
        }

        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        EnsureDynamicTransformCapacity(count: program.RequiredDynamicTransformCapacity);

        // The program words go through their region like every other table, so a frame in flight keeps reading the words
        // its slot was sent. The region keeps room for the shading tail the tables last packed after it.
        EnsureProgramCapacity(program: program, tailWords: m_shadeTailWords);
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();

        var copied = 0L;

        if (byDelta) {
            _ = m_programRegion.WriteRuns(
                head: program.FieldWords,
                runs: runs!,
                tail: program.ShadingWords
            );
            for (var run = 0; (run < runs!.Count); run++) { copied += runs.Length(index: run); }
        } else {
            WriteProgramWords(program: program);
            copied = program.WordCount;
        }
        ProgramUploads++;
        ProgramWordsWritten += copied;
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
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
            //
            // A program composed from segments names the slots its changed segments read (SdfProgramChanges.Slots): every
            // other slot is read by the same instances as before, so it keeps its history.
            var slots = program.RequiredDynamicTransformCapacity;

            if ((changes is not null) && ReferenceEquals(objA: delta?.To, objB: program)) {
                foreach (var (first, end) in changes.Slots) {
                    var length = (Math.Min(val1: end, val2: slots) - first);

                    if (length > 0) {
                        m_reseatedTransforms.Add(length: length, start: first);
                        m_programSlotCuts.Add(length: length, start: first);
                    }
                }
            } else if (slots > 0) {
                m_reseatedTransforms.Add(length: slots, start: 0);
                m_programSlotCuts.Add(length: slots, start: 0);
            }
        }
        marks[5] = System.Diagnostics.Stopwatch.GetTimestamp();
        ReconfigureWork();
        marks[6] = System.Diagnostics.Stopwatch.GetTimestamp();
        Puck.Abstractions.LongSteps.Note(marks: marks, steps: UploadSteps, source: "Puck.SdfVm", tag: (byDelta ? "[sdf.pack] long program" : ((delta is null) ? "[sdf.pack] long program whole, no delta" : "[sdf.pack] long program whole, a delta from another program")), countName: "words", count: program.WordCount);
    }

    // The steps a long program upload's diagnostic line names, in the order UploadProgram runs them: checking the
    // instruction set, comparing the program with the one held, growing the tables, writing the words (the delta's runs,
    // or the whole program compared with what the region holds), the rows and signatures read from it, and the work's
    // reconfiguration.
    private static readonly string[] UploadSteps = ["validate", "compare", "grow", "write", "rows", "work"];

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
    // field rebuild compares them, by the delta's runs where it has them: a run over the field's words is a word that
    // may differ (runs merge across small gaps, so this may say changed where nothing did, never the reverse).
    private static bool SameProgramGeometry(SdfProgram previous, SdfProgram current, Puck.Abstractions.Gpu.GpuUploadRuns? runs) =>
        ((previous.ShadingWords.Length == current.ShadingWords.Length) &&
        previous.Appearance.ScreenSurfaces.SequenceEqual(second: current.Appearance.ScreenSurfaces) &&
        (current.SharesField(other: previous) || ((runs is null)
            ? current.FieldWords.SequenceEqual(other: previous.FieldWords)
            : ((previous.FieldWords.Length == current.FieldWords.Length) && !runs.Overlaps(length: current.FieldWords.Length, start: 0)))));
}
