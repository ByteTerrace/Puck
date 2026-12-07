using System.Numerics;

namespace Puck.World.Client;

/// <summary>What a followed ground window covers (<see cref="WorldGroundWindow"/>).</summary>
/// <param name="Cell">The edge of one column, in metres, above zero.</param>
/// <param name="Top">The height a column's search starts from.</param>
/// <param name="Bottom">The height a column's search gives up at, below <paramref name="Top"/>.</param>
/// <param name="Reach">How far a new window reaches each way from the focus it starts round, in metres.</param>
/// <param name="Slack">How far the focus may move from where the window started before a window round it takes its
/// place, in metres, below <paramref name="Reach"/>: what a reader needs round the focus is the reach less this.</param>
/// <param name="Workers">The most threads that derive tiles at once, at least one: a few beside a running World, so its
/// frame keeps its cores.</param>
public readonly record struct WorldGroundReach(float Cell, float Top, float Bottom, float Reach, float Slack, int Workers = 2);
/// <summary>
/// A window of the world's ground lattice that follows a focus (<see cref="WorldGroundHeights"/>): the square of a reach
/// either side of the focus, derived on a few workers beside the caller, nearest the focus first. The one follower every
/// reader of the ground round a moving point shares (a minimap round its body, the renderer round its eye).
/// <para>A new field, a change of what the window covers, or a focus that has moved its slack from where the window
/// started, starts a window round the focus and stops the derivation of the one before. A window shares every tile it
/// has in common with the last, and with any other window of its cell, through the lattice's own tiles, so a step costs
/// the tiles it uncovers and an edit the tiles it changed.</para>
/// <para><see cref="Follow"/> is cheap while the window holds (two comparisons), and is called by one thread at a time;
/// the landings arrive on the derivation's threads.</para>
/// </summary>
public sealed class WorldGroundWindow : IDisposable {
    private readonly Lock m_gate = new();

    private CancellationTokenSource? m_cancel;
    private WorldQueryField? m_field;
    private WorldGroundReach m_reach;
    private WorldGroundGrid m_grid;
    private string? m_fault;

    /// <summary>Gets the field the window derives, or <see langword="null"/> before the first.</summary>
    public WorldQueryField? Field {
        get { lock (m_gate) { return m_field; } }
    }
    /// <summary>Gets the lattice window being derived; no columns before the first.</summary>
    public WorldGroundGrid Grid {
        get { lock (m_gate) { return m_grid; } }
    }
    /// <summary>Gets why the window's derivation failed, or <see langword="null"/>; cleared by the next window.</summary>
    public string? Fault {
        get { lock (m_gate) { return m_fault; } }
    }

    /// <summary>Follows a focus over a field: starts a window round it when the field or what the window covers changed,
    /// or the focus has moved the reach's slack from where the window started.</summary>
    /// <param name="field">The presentation query field whose ground is derived.</param>
    /// <param name="focus">The point followed; its X and Z place the window.</param>
    /// <param name="reach">What the window covers.</param>
    /// <param name="landed">Called on a derivation thread with the heights so far, as each tile but the last lands, then
    /// once with the complete heights; the token is cancelled once a later window has taken this one's place, and a
    /// reader publishes nothing for a cancelled window.</param>
    /// <returns>Whether a new window started.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public bool Follow(WorldQueryField field, Vector3 focus, WorldGroundReach reach, Action<WorldGroundHeights, CancellationToken> landed) {
        ArgumentNullException.ThrowIfNull(argument: field);
        ArgumentNullException.ThrowIfNull(argument: landed);

        WorldGroundGrid grid;
        CancellationToken cancel;

        lock (m_gate) {
            if (ReferenceEquals(objA: field, objB: m_field) && (reach == m_reach) && Holds(focus: focus, reach: (reach.Reach - reach.Slack), window: m_grid)) { return false; }
            grid = WorldGroundGrid.Aligned(bottom: reach.Bottom, cell: reach.Cell, maxX: (focus.X + reach.Reach), maxZ: (focus.Z + reach.Reach), minX: (focus.X - reach.Reach),
                minZ: (focus.Z - reach.Reach), top: reach.Top);
            m_field = field;
            m_reach = reach;
            m_grid = grid;
            m_fault = null;
            m_cancel?.Cancel();
            m_cancel?.Dispose();
            m_cancel = new CancellationTokenSource();
            cancel = m_cancel.Token;
        }

        _ = Task.Run(action: () => {
            try {
                var ground = WorldGroundHeights.Derive(
                    cancel: cancel,
                    focus: new Vector2(x: focus.X, y: focus.Z),
                    grid: grid,
                    ground: WorldMap.GroundOf(field: field),
                    landed: heights => {
                        if (!heights.Complete) { landed(arg1: heights, arg2: cancel); }
                    },
                    workers: Math.Max(val1: 1, val2: reach.Workers)
                );

                landed(arg1: ground, arg2: cancel);
            } catch (Exception exception) when ((exception is not OperationCanceledException)) {
                lock (m_gate) {
                    if (!cancel.IsCancellationRequested) { m_fault = exception.Message; }
                }
            }
        }, cancellationToken: cancel);

        return true;
    }
    /// <summary>Stops the window's derivation and forgets the window, so the next <see cref="Follow"/> starts one.</summary>
    public void Dispose() {
        lock (m_gate) {
            m_cancel?.Cancel();
            m_cancel?.Dispose();
            m_cancel = null;
            m_field = null;
            m_grid = default;
        }
    }

    // Whether a window holds the square of a reach either side of a focus.
    private static bool Holds(WorldGroundGrid window, Vector3 focus, float reach) =>
        ((window.Width > 0) && ((focus.X - reach) >= window.MinX) && ((focus.Z - reach) >= window.MinZ) &&
            ((focus.X + reach) <= (window.MinX + (window.Width * window.Cell))) && ((focus.Z + reach) <= (window.MinZ + (window.Height * window.Cell))));
}
