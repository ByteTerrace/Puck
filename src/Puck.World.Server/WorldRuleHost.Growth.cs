namespace Puck.World.Server;

public sealed partial class WorldRuleHost {
    private WorldRuleCompilation? m_growthCompilation;
    private StateArena? m_growthArena;
    private ulong m_growthTick = ulong.MaxValue;
    private long m_growthPriceStart;

    private void BeginGrowthTick(ulong engineTick) {
        if (m_growthTick == engineTick) { return; }
        m_growthTick = engineTick;
        m_growthPriceStart = Arena.ReservationPriceCharged;
    }

    private void ConfigureGrowthAdmission() {
        if (Arena is not { } arena) { return; }
        if (!ReferenceEquals(objA: arena, objB: m_growthArena)) {
            m_growthArena = arena;
            m_growthTick = ulong.MaxValue;
        }
        arena.GrowthAdmission = new GrowthAdmission(arena: arena, host: this).Admit;
    }
    // Admits a growth of the arena the host drives against the tick's growth budget. The host owns its arena; the arena
    // must not own the host, whose server any holder of the arena (a reader's binding, a projection's bound values)
    // would otherwise keep alive with it. While the host runs it is reachable through its server, so the weak reference
    // always resolves for the host's own growth; an arena whose host is gone has no budget left to judge by and admits.
    private sealed class GrowthAdmission(StateArena arena, WorldRuleHost host) {
        private readonly WeakReference<WorldRuleHost> m_host = new(target: host);

        public string? Admit(ArenaReservation proposed) => (m_host.TryGetTarget(target: out var target) ? target.AdmitGrowth(arena: arena, proposed: proposed) : null);
    }
    // A reservation is priced by the rows it changes (ArenaReservation.Price), so growing one row costs what that row
    // adds however large the arena is. The tick's spending is the prices it committed, never the work the storage
    // performed, so admission reads logical state and input alone: an arena restored from a checkpoint, whose rows
    // sit compactly where the live arena's had moved, admits exactly what the live arena admitted. Every reservation the
    // host's arena commits passes here first, a scope restore's included, so a restore counts toward the tick it runs in.
    private string? AdmitGrowth(StateArena arena, ArenaReservation proposed) {
        BeginGrowthTick(engineTick: Host.CompletedEngineTicks);
        var spent = (arena.ReservationPriceCharged - m_growthPriceStart);

        // Every committed reservation and this proposal may also need rolling back.
        return m_growthCompilation?.RefuseReservation(growthWork: (2L * (spent + proposed.Price)));
    }
}
