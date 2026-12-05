using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    // The actors of the channels' timed presses and pending taps, behind their write door. The tables are immutable,
    // so a write replaces one, and only when the actor differs.
    private readonly VersionedRecord<BodyScriptActorsSection> m_scriptActors;

    private ref readonly BodyScriptActorsSection ScriptActors => ref m_scriptActors.Read;

    // Sets the actor of one channel's pending tap or of its timed press.
    private void SetScriptActor(bool pending, int ordinal, Principal actor) {
        var table = (pending ? ScriptActors.Pending : ScriptActors.Timers);

        if (table[ordinal] == actor) { return; }
        table = table.SetItem(index: ordinal, item: actor);
        m_scriptActors.Write = (pending ? (ScriptActors with { Pending = table }) : (ScriptActors with { Timers = table }));
    }
    // Replaces both tables from per-channel actors, keeping a table whose actors are already those.
    private void SetScriptActors(ReadOnlySpan<Principal> timers, ReadOnlySpan<Principal> pending) {
        var replaced = new BodyScriptActorsSection(
            Pending: BodyScriptActorsSection.Table(actors: pending, current: ScriptActors.Pending),
            Timers: BodyScriptActorsSection.Table(actors: timers, current: ScriptActors.Timers)
        );

        if (replaced != ScriptActors) { m_scriptActors.Write = replaced; }
    }
    private readonly Principal[] m_inputScriptActorScratch = new Principal[ActionLaneCount];

    private List<Principal>? m_scriptActorScratch;
    private PlayerIntent m_scriptAccepted;

    // The tape and lane timers own durations. This pass only admits their current observations and substitutes accepted
    // values before the motion/action fold: scripted input reaches the body through the input runtime's admission or not
    // at all, so a refused script never drives, and a body outside a population (no runtime) takes none.
    private PlayerIntent AdmitScriptInput(PlayerIntent tape, Principal tapeActor, ulong tick, int body) {
        m_scriptAccepted = default;
        var runtime = m_stateLane?.Input;

        if (runtime is null) { return default; }
        var actors = m_scriptActorScratch;

        actors?.Clear();
        if (tapeActor != default) { (actors ??= m_scriptActorScratch = []).Add(item: tapeActor); }
        for (var ordinal = 0; (ordinal < ActionLaneCount); ordinal++) {
            if (Action.TimerTicks[ordinal] == 0) { continue; }
            actors ??= m_scriptActorScratch = [];
            if (!actors.Contains(item: ScriptActors.Timers[ordinal])) { actors.Add(item: ScriptActors.Timers[ordinal]); }
        }
        var acceptedTape = default(PlayerIntent);
        var ownerObserved = false;

        if (actors is not null) {
            foreach (var actor in actors) {
                var image = ((actor == tapeActor) ? tape : default);

                for (var ordinal = 0; (ordinal < ActionLaneCount); ordinal++) {
                    if ((Action.TimerTicks[ordinal] > 0) && (ScriptActors.Timers[ordinal] == actor)) {
                        image = image.WithChannel(ordinal: ordinal, value: ((m_channelShapes[ordinal] == ChannelShape.Binary)
                            ? ((Action.TimerValues[ordinal] >= m_channelThresholds[ordinal]) ? FixedQ4816.One : FixedQ4816.Zero)
                            : Action.TimerValues[ordinal]));
                    }
                }
                var accepted = runtime.AdmitScriptSnapshot(actor: actor, body: body, image: image, owned: out var owned, tick: tick);

                ownerObserved |= owned;
                if (actor == tapeActor) { acceptedTape = accepted; }
                for (var ordinal = 0; (ordinal < ActionLaneCount); ordinal++) {
                    if ((Action.TimerTicks[ordinal] > 0) && (ScriptActors.Timers[ordinal] == actor)) {
                        m_scriptAccepted = m_scriptAccepted.WithChannel(ordinal: ordinal, value: accepted[ordinal]);
                    }
                }
            }
        }
        runtime.CompleteBodyScripts(body: body, ownerObserved: ownerObserved, tick: tick);
        return acceptedTape;
    }
}
