using System.Diagnostics;
using System.Numerics;

using Puck.SdfVm;

namespace Puck.World.Client;

/// <summary>
/// The ground window a scene's frames carry (<c>render.ground</c>, <see cref="WorldRenderGround"/>): a window of the
/// world's ground lattice that follows the scene's first view (<see cref="WorldGroundWindow"/>), published as the
/// immutable lattice the renderer packs (<see cref="SdfGroundLattice"/>, <see cref="SdfFrameContent.Ground"/>).
/// <para>The window is derived a tile wider than the authored reach, and one round the eye takes its place once the eye
/// has moved half a tile, so the lattice a frame carries holds the authored reach round the eye while the next
/// derives. The first window of a scene is published as its tiles land, nearest the eye first; a later one only whole,
/// so a column the frame already reads never goes back to unknown.</para>
/// </summary>
internal sealed class WorldFrameGround : IDisposable {
    // How often the first window is published again while its tiles land.
    private static readonly TimeSpan PartialInterval = TimeSpan.FromMilliseconds(milliseconds: 200);

    private readonly WorldGroundWindow m_window = new();
    private readonly Action<WorldGroundHeights, CancellationToken> m_landed;

    private SdfGroundLattice? m_lattice;
    private long m_published;

    /// <summary>Initializes a new instance of the <see cref="WorldFrameGround"/> class.</summary>
    public WorldFrameGround() => m_landed = Landed;

    /// <summary>Gets why the window's derivation failed, or <see langword="null"/>.</summary>
    public string? Fault => m_window.Fault;

    /// <summary>Follows the scene's first view and returns the lattice its frame carries.</summary>
    /// <param name="ground">The world's authored window, or <see langword="null"/> for none.</param>
    /// <param name="field">The scene's presentation query field, or <see langword="null"/> while it builds.</param>
    /// <param name="eye">The first view's camera position.</param>
    /// <returns>The latest lattice, or <see langword="null"/> where the world authors no window or none has landed.</returns>
    public SdfGroundLattice? Follow(WorldRenderGround? ground, WorldQueryField? field, Vector3 eye) {
        if (ground is null) {
            if (Volatile.Read(location: ref m_lattice) is not null) {
                m_window.Dispose();
                Volatile.Write(location: ref m_lattice, value: null);
            }

            return null;
        }
        if (field is not null) {
            var tile = (WorldGroundHeights.TileColumns * ground.Cell);

            _ = m_window.Follow(field: field, focus: eye, landed: m_landed,
                reach: new WorldGroundReach(Bottom: WorldRenderGround.Bottom, Cell: ground.Cell, Reach: (ground.Reach + tile), Slack: (tile / 2f), Top: ground.Top));
        }

        return Volatile.Read(location: ref m_lattice);
    }
    /// <summary>Stops the window's derivation.</summary>
    public void Dispose() => m_window.Dispose();

    private void Landed(WorldGroundHeights heights, CancellationToken cancel) {
        if (!heights.Complete) {
            var last = Interlocked.Read(location: ref m_published);

            if ((Volatile.Read(location: ref m_lattice) is { } held) && !SameWindow(grid: heights.Grid, lattice: held)) { return; }
            if ((Stopwatch.GetElapsedTime(startingTimestamp: last) < PartialInterval) || (Interlocked.CompareExchange(comparand: last, location1: ref m_published, value: Stopwatch.GetTimestamp()) != last)) { return; }
        }

        var grid = heights.Grid;
        var lattice = new SdfGroundLattice(cell: grid.Cell, columns: grid.Width, heights: heights.Heights, minX: grid.MinX, minZ: grid.MinZ, rows: grid.Height);

        if (!cancel.IsCancellationRequested) { Volatile.Write(location: ref m_lattice, value: lattice); }
    }
    // Whether a published lattice stands on a derivation's window: a window still landing replaces only its own earlier
    // landings.
    private static bool SameWindow(SdfGroundLattice lattice, WorldGroundGrid grid) =>
        ((lattice.MinX == grid.MinX) && (lattice.MinZ == grid.MinZ) && (lattice.Cell == grid.Cell) && (lattice.Columns == grid.Width) && (lattice.Rows == grid.Height));
}
