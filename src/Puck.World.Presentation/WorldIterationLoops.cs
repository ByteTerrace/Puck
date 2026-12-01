using Puck.World.Protocol;

namespace Puck.World;

/// <summary>
/// One edit loop of <see cref="WorldIterationClock"/>: when it began, what its edit must move past, and the timestamp each
/// stage first held. The clock's stage readers write it; <see cref="WorldIterationLoops"/> decides which loops are followed.
/// </summary>
/// <param name="number">The loop's number.</param>
/// <param name="name">The loop's name, as <c>world.iteration</c> reports it.</param>
/// <param name="started">The stopwatch timestamp the loop is timed from.</param>
/// <param name="after">The document version the loop's edit must move past.</param>
/// <param name="shaderInstalls">The kernel batches installed when the loop began.</param>
/// <param name="named">Whether a script named the loop, so the reload that follows joins it.</param>
public sealed class WorldIterationLoop(long number, string name, long started, WorldDocumentVersion after, long shaderInstalls, bool named) {
    /// <summary>Gets the loop's number.</summary>
    public long Number { get; } = number;
    /// <summary>Gets the loop's name.</summary>
    public string Name { get; } = name;
    /// <summary>Gets the stopwatch timestamp the loop is timed from.</summary>
    public long Started { get; } = started;
    /// <summary>Gets the document version the loop's edit must move past.</summary>
    public WorldDocumentVersion After { get; } = after;
    /// <summary>Gets the kernel batches installed when the loop began.</summary>
    public long ShaderInstalls { get; } = shaderInstalls;
    /// <summary>Gets whether a script named the loop.</summary>
    public bool Named { get; } = named;
    /// <summary>Gets the simulation tick a live state edit began at: a frame carries the edit once the feed has collected a
    /// tick after it. Null for a document or kernel edit.</summary>
    public ulong? LiveTick { get; init; }
    /// <summary>Gets the code revision a hot-reload edit applied: a frame carries the edit once the composition emitted
    /// under it. Null for any other edit.</summary>
    public int? Code { get; init; }
    /// <summary>Gets or sets the kernel reload request the edit made, or zero for a document edit.</summary>
    public long ShaderRequest { get; set; }
    /// <summary>Gets or sets the first produced frame observed since the loop began.</summary>
    public long? First { get; set; }
    /// <summary>Gets or sets when a frame first rendered the edit.</summary>
    public long? Frame { get; set; }
    /// <summary>Gets or sets when every shading program the frame runs first drew with its own kernel.</summary>
    public long? Shaded { get; set; }
    /// <summary>Gets or sets the longest wait between two produced frames, or from the edit to the first frame after it, until
    /// the shaded stage held, in stopwatch ticks. The wait before the first frame the host ever produced is never a
    /// sample.</summary>
    public long WorstFrame { get; set; }
    /// <summary>Gets or sets when every mesh group first drew its own geometry.</summary>
    public long? Shown { get; set; }
    /// <summary>Gets or sets when the bakes first settled and were resident.</summary>
    public long? Meshes { get; set; }
    /// <summary>Gets or sets when the irradiance volume first converged: the settled frame.</summary>
    public long? Lit { get; set; }
    /// <summary>Gets or sets the bake readiness's frame count when the frame stage held.</summary>
    public long ContentMark { get; set; }
    /// <summary>Gets or sets the irradiance volume's lighting matches when the frame stage held.</summary>
    public long LightingMark { get; set; }
    /// <summary>Gets or sets the stopwatch ticks the lit stage waited on each irradiance settling term, lowest bit first,
    /// from the frame stage until the lit stage held; null before the frame stage.</summary>
    public long[]? LitWaits { get; set; }
    /// <summary>Gets or sets the produced-frame count when the loop's first frame was observed, or -1 before.</summary>
    public long PresentedAtStart { get; set; } = -1;
    /// <summary>Gets or sets the frames produced since the loop began.</summary>
    public long Presented { get; set; }
    /// <summary>Gets or sets the composition's program builds when the loop began, or -1 before.</summary>
    public long BuildsAtStart { get; set; } = -1;
    /// <summary>Gets or sets the program builds since the loop began.</summary>
    public long Builds { get; set; }
    /// <summary>Gets or sets the composition's appearance builds when the loop began, or -1 before.</summary>
    public long AppearancesAtStart { get; set; } = -1;
    /// <summary>Gets or sets the appearance builds since the loop began.</summary>
    public long Appearances { get; set; }
    /// <summary>Gets or sets the ledger's work counts when the loop began.</summary>
    public long[] WorkAtStart { get; init; } = [];
    /// <summary>Gets or sets the ledger's work counts when the loop settled.</summary>
    public long[]? WorkAtLit { get; set; }
    /// <summary>Gets or sets why the loop stopped before it settled, or null while it runs or once it settled.</summary>
    public string? Ended { get; set; }
    /// <summary>Gets whether the loop still runs: it has neither settled nor ended.</summary>
    public bool Open => ((Lit is null) && (Ended is null));
    /// <summary>Gets or sets the loop this one superseded when it began, which resumes if this one ends with no edit.</summary>
    public WorldIterationLoop? Supersedes { get; set; }
    /// <summary>Gets or sets whether this loop ended with no edit and gave the latest back to the loop it superseded: it stays
    /// in the report but is never the latest.</summary>
    public bool Withdrawn { get; set; }

    /// <summary>Takes the stages a loop that made no edit recorded, for the loop whose edit those frames showed. The frame
    /// that carried the withdrawn loop's stages came from the superseded loop's edit, since the withdrawn loop made none.</summary>
    /// <param name="from">The withdrawn loop.</param>
    /// <remarks>Nothing is taken once this loop reached its own frame, or when <paramref name="from"/> reached none.</remarks>
    public void Adopt(WorldIterationLoop from) {
        if ((Frame is not null) || (from.Frame is null)) { return; }
        First ??= from.First;
        WorstFrame = Math.Max(val1: WorstFrame, val2: from.WorstFrame);
        Frame = from.Frame;
        Shaded = from.Shaded;
        Shown = from.Shown;
        Meshes = from.Meshes;
        ContentMark = from.ContentMark;
        LightingMark = from.LightingMark;
        LitWaits = (long[]?)from.LitWaits?.Clone();
    }
}

/// <summary>
/// The loops <see cref="WorldIterationClock"/> keeps besides the boot's, and the rule for which of them follow the
/// frames: a new loop supersedes the latest open one, a loop that ends with no edit gives the latest back to the loop it
/// superseded, and a superseded loop keeps following frames only until its successor's edit installs.
/// </summary>
/// <remarks>The invariant is that no loop is stranded: a loop that began and was superseded is, until the loop that
/// superseded it settles, either the successor's own to resume (it ended with no edit) or stopped there with its reason
/// set; it is never left open with nothing advancing it. <see cref="Follow"/> and <see cref="End"/> are the only doors
/// that move the latest, and both keep the superseded link until the successor settles.</remarks>
public sealed class WorldIterationLoops {
    // The loops kept for world.iteration.
    private const int Capacity = 16;

    private readonly List<WorldIterationLoop> m_loops = [];
    private long m_count;

    /// <summary>Gets the kept loops, oldest first, withdrawn ones included.</summary>
    public IReadOnlyList<WorldIterationLoop> All => m_loops;

    /// <summary>Gets how many loop numbers have been given out, the boot's included.</summary>
    public long Count => m_count;

    /// <summary>Gets the latest loop that made an edit or may yet: the last begun, past any withdrawn after it.</summary>
    public WorldIterationLoop? Latest {
        get {
            for (var index = (m_loops.Count - 1); (index >= 0); index--) {
                if (!m_loops[index].Withdrawn) { return m_loops[index]; }
            }
            return null;
        }
    }

    /// <summary>Gives out the next loop number.</summary>
    /// <returns>The number.</returns>
    public long NextNumber() => ++m_count;

    /// <summary>Supersedes the latest loop while it runs, for a loop about to begin.</summary>
    /// <param name="number">The new loop's number.</param>
    /// <param name="name">The new loop's name.</param>
    /// <returns>The loop to set as the new loop's <see cref="WorldIterationLoop.Supersedes"/>, or <see langword="null"/>.</returns>
    public WorldIterationLoop? Supersede(long number, string name) {
        if (Latest is not { Open: true } open) { return null; }
        open.Ended = $"superseded by #{number} {name}";
        return open;
    }

    /// <summary>Adds a begun loop and drops the oldest past the kept count.</summary>
    /// <param name="loop">The loop.</param>
    public void Add(WorldIterationLoop loop) {
        m_loops.Add(item: loop);
        if (m_loops.Count > Capacity) {
            var dropped = m_loops[0];

            m_loops.RemoveAt(index: 0);
            foreach (var kept in m_loops) {
                if (ReferenceEquals(objA: kept.Supersedes, objB: dropped)) { kept.Supersedes = null; }
            }
        }
    }

    /// <summary>Ends a loop that made no edit (its reload refused, or its source unchanged), so it supersedes nothing: it stays
    /// in the report as withdrawn and the loop it superseded takes its place.</summary>
    /// <param name="number">The loop's number.</param>
    /// <param name="reason">Why the loop ended.</param>
    /// <param name="afterFrame">Whether the loop may be withdrawn after it reached its frame, as long as it has not settled,
    /// which it can when it began while an earlier edit was still in flight and that edit's frame was taken for its own:
    /// the stages it recorded then go to the loop it superseded (<see cref="WorldIterationLoop.Adopt"/>). A refusal passes
    /// <see langword="false"/>, since a refused edit may have partly installed.</param>
    /// <returns>The loop that resumed with its line unreported (it had settled meanwhile), or <see langword="null"/>.</returns>
    public WorldIterationLoop? End(long number, string reason, bool afterFrame) {
        var index = m_loops.FindIndex(match: loop => (loop.Number == number));

        if ((index < 0) || (m_loops[index] is not { Withdrawn: false } ended)) { return null; }
        if ((ended.Frame is not null) && (!afterFrame || (ended.Supersedes is null) || (ended.Lit is not null))) { return null; }

        var later = Successor(index: index);
        var resumed = ended.Supersedes;

        // The latest ends only while it runs; a superseded loop only while the loop after it may still resume it.
        if ((later is null) ? (ended.Ended is not null) : !ReferenceEquals(objA: later.Supersedes, objB: ended)) { return null; }
        ended.Ended = reason;
        if ((later is null) && (resumed is null)) { return null; }
        ended.Withdrawn = true;
        ended.Supersedes = null;
        for (var behind = resumed; (behind is not null); behind = behind.Supersedes) { behind.Adopt(from: ended); }
        if (later is not null) {
            later.Supersedes = resumed;
            return null;
        }
        resumed!.Ended = null;
        return ((resumed.Lit is not null) ? resumed : null);
    }

    // The loop after the one at an index that is not withdrawn, or null when it is the latest.
    private WorldIterationLoop? Successor(int index) {
        for (var next = (index + 1); (next < m_loops.Count); next++) {
            if (!m_loops[next].Withdrawn) { return m_loops[next]; }
        }
        return null;
    }

    /// <summary>Advances the latest open loop over a frame, and the loops it superseded while it may still end with no edit.
    /// Allocates nothing while no stage changes.</summary>
    /// <param name="advance">Advances one loop over the frame; its flag says whether the loop prints its line once it
    /// settles, which only the latest does.</param>
    /// <remarks>Until the latest reaches its frame it may still end with no edit and give the latest back, so each loop it
    /// would resume keeps following frames. Once its edit installs they stop, since the next frames can no longer tell
    /// the loops apart; the link stays until the latest settles, so a latest that then ends with no edit (its frame was an
    /// earlier edit's) hands what it recorded to the loop it superseded (<see cref="End"/>).</remarks>
    public void Follow(Action<WorldIterationLoop, bool> advance) {
        if (Latest is not { Open: true } latest) { return; }
        advance(latest, true);
        if (latest.Lit is not null) {
            latest.Supersedes = null;
            return;
        }
        if (latest.Frame is not null) { return; }
        for (var behind = latest.Supersedes; (behind is not null); behind = behind.Supersedes) {
            if (behind.Lit is null) { advance(behind, false); }
        }
    }
}
