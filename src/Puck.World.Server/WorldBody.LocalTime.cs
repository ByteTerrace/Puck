using Puck.Maths;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    // A fraction of one engine tick, retained on rate changes, checkpoint restores and authority transfers.
    private ushort m_localTimeFraction;

    internal FixedQ4816 LocalTimeRate => m_stateLane is { LocalTimeRateSlot: >= 0 } lane
        ? FixedQ4816.Max(FixedQ4816.Zero, StateCounter(lane.LocalTimeRateSlot))
        : FixedQ4816.One;

    // Rigid bodies consume their time when admitted to the shared solver, including newly awakened bodies.
    internal ulong MotionStepTicks(ulong elapsed) {
        var local = LocalTicks(elapsed, consume: !IsRigid || m_carriedByIndex >= 0);
        if (local == 0) {
            m_previousPosition = m_position;
        }
        return local;
    }

    private ulong LocalTicks(ulong elapsed, bool consume = true) {
        if (consume) { return FixedTickConversion.LocalTicks(elapsed, LocalTimeRate, ref m_localTimeFraction); }
        var fraction = m_localTimeFraction;
        return FixedTickConversion.LocalTicks(elapsed, LocalTimeRate, ref fraction);
    }
}
