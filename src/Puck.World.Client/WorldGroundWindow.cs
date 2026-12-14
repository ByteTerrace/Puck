using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;

namespace Puck.World.Client;

/// <summary>What a followed ground window covers (<see cref="WorldGroundWindow"/>).</summary>
/// <param name="Cell">The edge of one column, in metres, above zero.</param>
/// <param name="Top">The height a column's search starts from.</param>
/// <param name="Bottom">The height a column's search gives up at, below <paramref name="Top"/>.</param>
/// <param name="Reach">How far a new window reaches each way from the focus it starts round, in metres.</param>
/// <param name="Slack">How far the focus may move from where the window started before a window round it takes its
/// place, in metres, below <paramref name="Reach"/>: what a reader needs round the focus is the reach less this.</param>
/// <param name="Workers">The tiles a unit of the window's derivation lands at once, the partitions of its fork, at least
/// one: a few beside a running World, and the pool's cap decides how many workers take them.</param>
public readonly record struct WorldGroundReach(float Cell, float Top, float Bottom, float Reach, float Slack, int Workers = 2);
/// <summary>
/// A window of the world's ground lattice that follows a focus (<see cref="WorldGroundHeights"/>): the square of a reach
/// either side of the focus, derived as a background job of the bake's class on the presentation's pool, a batch of tiles
/// a unit, nearest the focus first, and drawn as its tiles land. The one follower every reader of the ground round a
/// moving point shares (a minimap round its body).
/// <para>A new field, a change of what the window covers, or a focus that has moved its slack from where the window
/// started, starts a window round the focus and cancels the derivation of the one before. A window shares every tile it
/// has in common with the last, and with any other window of its cell, through the lattice's own tiles, so a step costs
/// the tiles it uncovers and an edit the tiles it changed.</para>
/// <para>The derivation hands a drawing back whenever the reader's drawing answers one for the heights so far, and
/// settles with it; <see cref="Follow"/>, the reader's install point, lands what settled on its own thread
/// (<see cref="Drawing"/>) and sets the derivation going again while tiles are left, so a drawing ready before the reader
/// asks is the one it shows. <see cref="Follow"/> is cheap while the window holds (two comparisons and a drain), and is
/// called by one thread at a time.</para>
/// </summary>
/// <param name="jobs">The pool the derivation runs on: the presentation's, or <see langword="null"/> for the process's
/// offline pool (<see cref="JobPool.Offline"/>).</param>
public sealed class WorldGroundWindow(JobPool? jobs = null) : IDisposable {
    private readonly Lock m_gate = new();
    // The derivations and the channel they land through; one that the pool drops as it settles holds nothing to release.
    private readonly WorldClientJobs<Derivation> m_jobs = new(discard: static _ => { }, jobClass: JobClass.Bake, kind: "world-ground", pool: jobs);

    // The window's derivation, while it has tiles to land or a drawing to land; the follower's thread alone.
    private Derivation? m_derivation;
    private WorldQueryField? m_field;
    private WorldGroundReach m_reach;
    private WorldGroundGrid m_grid;
    private WorldGroundHeights? m_heights;
    private WorldMap? m_drawing;
    private string? m_fault;

    /// <summary>Gets the field the window derives, or <see langword="null"/> before the first.</summary>
    public WorldQueryField? Field {
        get { lock (m_gate) { return m_field; } }
    }
    /// <summary>Gets the lattice window being derived; no columns before the first.</summary>
    public WorldGroundGrid Grid {
        get { lock (m_gate) { return m_grid; } }
    }
    /// <summary>Gets the heights of the window being derived, its tiles landing, or <see langword="null"/> before the
    /// first.</summary>
    public WorldGroundHeights? Heights {
        get { lock (m_gate) { return m_heights; } }
    }
    /// <summary>Gets the latest drawing a derivation handed back and <see cref="Follow"/> landed: it stands until a later
    /// one, a new window's included, lands.</summary>
    public WorldMap? Drawing {
        get { lock (m_gate) { return m_drawing; } }
    }
    /// <summary>Gets why the window's derivation failed, or <see langword="null"/>; cleared by the next window.</summary>
    public string? Fault {
        get { lock (m_gate) { return m_fault; } }
    }

    /// <summary>Follows a focus over a field: lands what the derivation drew since the last call, then starts a window
    /// round the focus when the field or what the window covers changed, or the focus has moved the reach's slack from
    /// where the window started.</summary>
    /// <param name="field">The presentation query field whose ground is derived.</param>
    /// <param name="focus">The point followed; its X and Z place the window.</param>
    /// <param name="reach">What the window covers.</param>
    /// <param name="drawer">Makes, on the calling thread as a new window starts, what the window's derivation draws its
    /// heights with on the pool's worker as each batch of tiles lands: a drawing when one is due, or
    /// <see langword="null"/> while none is; the last tile's landing must draw.</param>
    /// <returns>Whether a new window started.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public bool Follow(WorldQueryField field, Vector3 focus, WorldGroundReach reach, Func<Func<WorldGroundHeights, WorldMap?>> drawer) {
        ArgumentNullException.ThrowIfNull(argument: field);
        ArgumentNullException.ThrowIfNull(argument: drawer);

        m_jobs.Drain(land: Land);
        lock (m_gate) {
            if (ReferenceEquals(objA: field, objB: m_field) && (reach == m_reach) && Holds(focus: focus, reach: (reach.Reach - reach.Slack), window: m_grid)) { return false; }
        }

        var grid = WorldGroundGrid.Aligned(bottom: reach.Bottom, cell: reach.Cell, maxX: (focus.X + reach.Reach), maxZ: (focus.Z + reach.Reach), minX: (focus.X - reach.Reach),
            minZ: (focus.Z - reach.Reach), top: reach.Top);
        WorldGroundHeights? heights = null;
        string? fault = null;

        try {
            heights = WorldGroundHeights.Start(focus: new Vector2(x: focus.X, y: focus.Z), grid: grid, ground: WorldMap.GroundOf(field: field));
        } catch (ArgumentException exception) {
            fault = exception.Message;
        }
        m_derivation?.Cancel();
        m_derivation = ((heights is null) ? null : new Derivation(field: field, draw: drawer(), heights: heights, width: Math.Max(val1: 1, val2: reach.Workers)));
        lock (m_gate) {
            m_field = field;
            m_reach = reach;
            m_grid = grid;
            m_heights = heights;
            m_fault = fault;
        }
        if (m_derivation is { } derivation) { m_jobs.Submit(job: derivation); }

        return true;
    }
    /// <summary>Cancels the window's derivation, lets go of what it would land, and forgets the window, so the next
    /// <see cref="Follow"/> starts one.</summary>
    public void Dispose() {
        m_derivation?.Cancel();
        m_derivation = null;
        m_jobs.Close();
        lock (m_gate) {
            m_field = null;
            m_grid = default;
            m_heights = null;
            m_drawing = null;
        }
    }

    // Lands a settled derivation of the window now followed: its drawing, or its fault, and sets it going again while
    // tiles are left. One a later window replaced lands nothing.
    private void Land(JobResult<Derivation> result) {
        var derivation = result.Job;

        if (!ReferenceEquals(objA: derivation, objB: m_derivation)) { return; }
        lock (m_gate) {
            if (result.Fault is { } fault) {
                m_fault = fault.SourceException.Message;
            } else if (derivation.Drawing is { } drawing) {
                m_drawing = drawing;
            }
        }
        derivation.Drawing = null;
        if (!derivation.Superseded && (result.Fault is null) && !derivation.Heights.Complete) {
            m_jobs.Submit(job: derivation);
        } else {
            m_derivation = null;
        }
    }
    // Whether a window holds the square of a reach either side of a focus.
    private static bool Holds(WorldGroundGrid window, Vector3 focus, float reach) =>
        ((window.Width > 0) && ((focus.X - reach) >= window.MinX) && ((focus.Z - reach) >= window.MinZ) &&
            ((focus.X + reach) <= (window.MinX + (window.Width * window.Cell))) && ((focus.Z + reach) <= (window.MinZ + (window.Height * window.Cell))));

    // One window's derivation: a unit lands a batch of tiles in landing order as one fork, at most `width` at once, then
    // asks the reader's drawing whether one is due; a drawing settles the job, which the follower lands and sets going
    // again while tiles are left.
    private sealed class Derivation(WorldQueryField field, WorldGroundHeights heights, int width, Func<WorldGroundHeights, WorldMap?> draw) : BackgroundJob {
        public WorldGroundHeights Heights { get; } = heights;
        // The drawing this run handed back; the follower takes it as it lands the run.
        public WorldMap? Drawing { get; set; }

        public bool Superseded { get; private set; }

        protected override JobStep RunUnit(JobUnit unit) {
            using var read = field.ReadCurrent();
            if (!ReferenceEquals(field, read.Field)) {
                Superseded = true;
                return JobStep.Done;
            }
            while (!unit.CancellationRequested && !Heights.Complete) {
                var batch = Heights.TakeTiles(count: width, partitions: out var partitions);

                unit.Fork(body: batch, partitions: partitions);
                if (draw(arg: Heights) is { } drawing) {
                    Drawing = drawing;
                    return JobStep.Done;
                }
                if (unit.Spent) { return JobStep.Continue; }
            }
            return JobStep.Done;
        }
    }
}
