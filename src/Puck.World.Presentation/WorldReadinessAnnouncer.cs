using Puck.Hosting.Jobs;
using Puck.SdfVm;

namespace Puck.World;

/// <summary>
/// Prints a World's readiness lines (<see cref="WorldReadinessLines"/>) on its own as each becomes true, so the launch that
/// admits it, a benchmark and any other reader see readiness without anyone issuing <c>world.wait</c>. The engine-ready line
/// prints once, the first time the engine reads ready. The bakes-settled line prints at the boot's settle and again at
/// every later settle: the bakes read settled by the predicate <c>world.wait bakes</c> waits on
/// (<see cref="IWorldBakeReadiness.IsSettledSince"/>), counted from the frame they were last seen unsettled, so a settle
/// prints once and a change that unsettles them and begins bake work (a reload, a row edit, a camera moved to new demand)
/// earns the next. A settle with no bake begun since the last line (<see cref="IWorldBakeReadiness.Work"/> unchanged) prints
/// nothing: the predicate also reads detail moving between tiers the library already held, such as a spare tier given back,
/// which bakes nothing. The host-promise line (<see cref="MemoryPromiseLine"/>) prints whenever the account's promised
/// host bytes have moved by <see cref="PromiseStep"/> or more since the last one, or have reached zero or left it, so
/// the launch that admits work beside the World reserves what the World has promised and not yet allocated.
/// Read on the host pump after each produced frame; allocates nothing while nothing changes.
/// </summary>
/// <param name="error">Receives the lines.</param>
/// <param name="settleFrames">The frames a settle is measured over (<see cref="SdfMeshTier.SettleFrames"/>): a failing
/// reading within that many frames of the mark is the predicate still measuring, not the bakes unsettled.</param>
public sealed class WorldReadinessAnnouncer(TextWriter error, int settleFrames = SdfMeshTier.SettleFrames) {
    /// <summary>The least movement, in bytes, of the promised host bytes that prints a new promise line: small beside
    /// what host admission decides in, and large enough that a bake admitting group after group prints a few lines a
    /// second at most.</summary>
    public const long PromiseStep = (64L << 20);

    // The promised host bytes the last promise line named.
    private long m_promised;
    private bool m_engine;
    private bool m_settled;
    private long m_mark;
    private bool m_printed;
    // The bake work count (IWorldBakeReadiness.Work) when the last settled line printed.
    private long m_printedWork;

    /// <summary>Reads the engine and the bakes after a produced frame, and prints each line whose fact has just become
    /// true.</summary>
    /// <param name="engineReady">Whether the rendering engine reads ready.</param>
    /// <param name="bakes">The presentation's mesh-path bake readiness.</param>
    /// <param name="tick">The world's last completed tick, which the lines name.</param>
    /// <param name="promised">The host bytes the process's memory account has promised and its owners have not yet
    /// allocated (<see cref="MemoryReading.Reserved"/>).</param>
    public void Observe(bool engineReady, IWorldBakeReadiness bakes, ulong tick, long promised) {
        if ((Math.Abs(value: (promised - m_promised)) >= PromiseStep) || ((promised == 0L) != (m_promised == 0L))) {
            m_promised = promised;
            error.WriteLine(value: MemoryPromiseLine.Of(bytes: promised));
        }
        if (engineReady && !m_engine) {
            m_engine = true;
            error.WriteLine(value: WorldReadinessLines.EngineReady(tick: tick));
        }
        if (bakes.IsSettledSince(mark: m_mark)) {
            // A settle prints when it is the first, or when bake work began since the last line: the predicate also reads
            // detail moving between tiers the library already held, which is no bake.
            if (m_settled || (m_printed && (bakes.Work == m_printedWork))) { return; }
            m_settled = true;
            m_printed = true;
            m_printedWork = bakes.Work;
            error.WriteLine(value: WorldReadinessLines.BakesSettled(tick: tick));
        } else if ((bakes.Frames - m_mark) >= settleFrames) {
            m_mark = bakes.Frames;
            m_settled = false;
        }
    }
}
