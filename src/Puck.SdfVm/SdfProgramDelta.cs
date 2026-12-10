using Puck.Abstractions.Gpu;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// The words a program differs in from the program built before it, found where the program is built, off the frame
/// thread, so tables that hold the earlier program upload the later one by copying only those words
/// (<see cref="SdfWorldTables.UploadProgram"/>). Runs are in words of the whole stream, the field's words then the appearance section; past
/// <see cref="GpuRegion.MaxCopyRuns"/> runs, neighbours pair up and the words between them are owed again.
/// </summary>
public sealed class SdfProgramDelta {
    // The program the delta is measured from, held weakly: the delta stands beside every frame of its later program, and
    // only tables that still hold the earlier one apply it (LeadsFrom), which keeps it alive themselves, so a strong
    // reference would keep a whole earlier program's words alive for as long as the later one stands.
    private readonly WeakReference<SdfProgram> m_from;

    // The programs built before the one the delta is measured from, latest first, each held weakly with the runs from it
    // to To: tables that never uploaded a program between (a frame held for a pipeline, a capture that replaced a
    // pending one) still copy only the words that differ from what they hold. A word that differs between an earlier
    // program and To differs across one of the steps between them, so the runs are the steps' runs together.
    private readonly (WeakReference<SdfProgram> From, GpuUploadRuns Runs)[] m_earlier;

    // The most programs back a delta leads from, past the one it is measured from.
    private const int EarlierSteps = 4;

    private SdfProgramDelta(SdfProgram from, SdfProgram to, GpuUploadRuns runs, (WeakReference<SdfProgram> From, GpuUploadRuns Runs)[] earlier) {
        m_earlier = earlier;
        m_from = new WeakReference<SdfProgram>(target: from);
        Runs = runs;
        To = to;
    }

    /// <summary>Finds the runs of words in which <see cref="To"/> differs from a program: the one the delta is measured
    /// from, or one of the few built before it.</summary>
    /// <param name="program">The program the tables hold.</param>
    /// <param name="runs">The runs to copy, when the delta leads from <paramref name="program"/>.</param>
    /// <returns><see langword="true"/> when tables that hold <paramref name="program"/> may upload <see cref="To"/> by
    /// copying <paramref name="runs"/> alone.</returns>
    public bool TryRunsFrom(SdfProgram? program, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out GpuUploadRuns? runs) {
        runs = null;
        if (program is null) { return false; }
        if (LeadsFrom(program: program)) {
            runs = Runs;
            return true;
        }
        foreach (var (from, earlier) in m_earlier) {
            if (from.TryGetTarget(target: out var held) && ReferenceEquals(objA: held, objB: program)) {
                runs = earlier;
                return true;
            }
        }
        return false;
    }

    /// <summary>Returns whether the delta is measured from a program: whether tables that hold
    /// <paramref name="program"/> may upload <see cref="To"/> by copying <see cref="Runs"/> alone.</summary>
    /// <param name="program">The program the tables hold.</param>
    /// <returns><see langword="true"/> when <paramref name="program"/> is the program the delta was measured from.</returns>
    public bool LeadsFrom(SdfProgram? program) => ((program is not null) && m_from.TryGetTarget(target: out var from) && ReferenceEquals(objA: from, objB: program));
    /// <summary>Gets the runs of words in which <see cref="To"/> differs from the program the delta was measured from,
    /// every word past that program's end included.</summary>
    public GpuUploadRuns Runs { get; }
    /// <summary>Gets the program the delta leads to.</summary>
    public SdfProgram To { get; }

    /// <summary>Returns the words <paramref name="to"/> differs in from <paramref name="from"/>.</summary>
    /// <param name="from">The earlier program.</param>
    /// <param name="to">The later program.</param>
    /// <param name="after">The delta that led to <paramref name="from"/>, whose earlier programs this delta leads from
    /// too (<see cref="TryRunsFrom"/>), or <see langword="null"/> for none.</param>
    /// <returns>The delta.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="from"/> or <paramref name="to"/> is
    /// <see langword="null"/>.</exception>
    public static SdfProgramDelta Between(SdfProgram from, SdfProgram to, SdfProgramDelta? after = null) {
        ArgumentNullException.ThrowIfNull(argument: from);
        ArgumentNullException.ThrowIfNull(argument: to);

        var runs = new GpuUploadRuns(
            capacity: GpuRegion.MaxCopyRuns,
            mergeGap: GpuRegion.StagedMergeGapWords
        );

        // A program that shares the earlier one's field shares its field words, so only the appearance section can
        // differ. Where the field's length moved, the appearance section starts at another word and is owed whole.
        var field = to.FieldWords.Length;

        if (!to.SharesField(other: from)) { _ = runs.AddDifferences(current: to.FieldWords, previous: from.FieldWords); }
        if (from.FieldWords.Length == field) {
            _ = runs.AddDifferences(current: to.ShadingWords, previous: from.ShadingWords, startWord: field);
        } else {
            runs.Add(length: to.ShadingWords.Length, start: field);
        }

        return new SdfProgramDelta(
            earlier: Earlier(after: after, from: from, runs: runs, to: to),
            from: from,
            runs: runs,
            to: to
        );
    }

    // The earlier programs a delta from `from` to `to` leads from: the one `after` is measured from and those before it,
    // each with its runs and this step's together, held to the words `to` has.
    private static (WeakReference<SdfProgram> From, GpuUploadRuns Runs)[] Earlier(SdfProgramDelta? after, SdfProgram from, SdfProgram to, GpuUploadRuns runs) {
        if ((after is null) || !ReferenceEquals(objA: after.To, objB: from)) { return []; }

        var words = (to.FieldWords.Length + to.ShadingWords.Length);
        var earlier = new (WeakReference<SdfProgram> From, GpuUploadRuns Runs)[Math.Min(val1: EarlierSteps, val2: (after.m_earlier.Length + 1))];

        for (var step = 0; (step < earlier.Length); step++) {
            var (before, through) = ((step == 0) ? (after.m_from, after.Runs) : after.m_earlier[(step - 1)]);
            var together = new GpuUploadRuns(
                capacity: GpuRegion.MaxCopyRuns,
                mergeGap: GpuRegion.StagedMergeGapWords
            );

            together.Append(source: through, limit: words);
            together.Append(source: runs, limit: words);
            earlier[step] = (before, together);
        }
        return earlier;
    }
}
