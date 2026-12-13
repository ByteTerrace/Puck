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
    [NotSection(NotSectionKind.Scratch)]
    private readonly Principal[] m_inputScriptActorScratch = new Principal[ActionLaneCount];

    [NotSection(NotSectionKind.Scratch)]
    private List<Principal>? m_scriptActorScratch;

    // What the tick's input pass admitted for the input this body holds for its actors (AdmitBodyScripts): each timed
    // press's accepted level by ordinal, and the front tape segment it found, with the image admitted for it. They are
    // the pass's output, rewritten by every pass before the step that reads them (TryBeginStep refuses a step whose pass
    // did not run), so they are no part of the body's continuation; a mapping install re-addresses them for the rest of
    // the tick (InstallInputMapping).
    [NotSection(NotSectionKind.Scratch)]
    private PlayerIntent m_scriptAccepted;
    [NotSection(NotSectionKind.Scratch)]
    private int m_passTapeSlot = -1;
    [NotSection(NotSectionKind.Scratch)]
    private Principal m_passTapeActor;
    [NotSection(NotSectionKind.Scratch)]
    private PlayerIntent m_passTapeIntent;
    [NotSection(NotSectionKind.Scratch)]
    private PlayerIntent m_passTapeAccepted;

    // Admits the input this body holds for its actors this tick: each actor's timed presses, and the front tape segment's
    // image for its actor, through that actor's own controller session. An input owner's own presses are not held here
    // (WorldInputRuntime.TryPress): the owner admits them itself. Scripted input reaches the body through this admission
    // or not at all, so a refused script never drives, and a body outside a population (no runtime) takes none.
    private void AdmitBodyScripts(int body, ulong tick) {
        m_scriptAccepted = default;
        m_passTapeSlot = -1;
        m_passTapeActor = default;
        m_passTapeIntent = default;
        m_passTapeAccepted = default;
        var runtime = m_stateLane?.Input;

        if ((runtime is null) || (!HoldsScriptedPress && (TapeCount == 0) && !runtime.HasBodyScripts(body: body))) { return; }
        // The segment the step will consume: the first with time left, as NextIntent finds it.
        for (var index = 0; (index < TapeCount); index++) {
            if (!(Tape.Remaining(index: index) > 0)) { continue; }
            m_passTapeSlot = index;
            m_passTapeActor = Tape.Segments[index].Actor;
            m_passTapeIntent = Tape.Segments[index].Intent;
            break;
        }
        var actors = m_scriptActorScratch;

        actors?.Clear();
        if (m_passTapeSlot >= 0) { (actors ??= m_scriptActorScratch = []).Add(item: m_passTapeActor); }
        for (var ordinal = 0; (ordinal < ActionLaneCount); ordinal++) {
            if (Action.TimerBaseTicks[ordinal] == 0UL) { continue; }
            actors ??= m_scriptActorScratch = [];
            if (!actors.Contains(item: ScriptActors.Timers[ordinal])) { actors.Add(item: ScriptActors.Timers[ordinal]); }
        }
        if (actors is not null) {
            foreach (var actor in actors) {
                var tape = ((m_passTapeSlot >= 0) && (actor == m_passTapeActor));
                var image = (tape ? m_passTapeIntent : default);

                for (var ordinal = 0; (ordinal < ActionLaneCount); ordinal++) {
                    if ((Action.TimerBaseTicks[ordinal] != 0UL) && (ScriptActors.Timers[ordinal] == actor)) {
                        image = image.WithChannel(ordinal: ordinal, value: ((m_channelShapes[ordinal] == ChannelShape.Binary)
                            ? ((Action.TimerValues[ordinal] >= m_channelThresholds[ordinal]) ? FixedQ4816.One : FixedQ4816.Zero)
                            : Action.TimerValues[ordinal]));
                    }
                }
                var accepted = runtime.AdmitBodyScript(actor: actor, body: body, image: image, tick: tick);

                if (tape) { m_passTapeAccepted = accepted; }
                for (var ordinal = 0; (ordinal < ActionLaneCount); ordinal++) {
                    if ((Action.TimerBaseTicks[ordinal] != 0UL) && (ScriptActors.Timers[ordinal] == actor)) {
                        m_scriptAccepted = m_scriptAccepted.WithChannel(ordinal: ordinal, value: accepted[ordinal]);
                    }
                }
            }
        }
        runtime.CompleteBodyScripts(body: body, tick: tick);
    }
    // The image the pass admitted for the tape segment the step consumed, or neutral when the step consumed another one
    // than the pass found: an unadmitted segment never drives.
    // A segment dequeued before it is the only way the step's front moves past the pass's, and only an exhausted one is
    // ever dequeued, so the step consumes the pass's segment exactly when it holds the pass's actor and image.
    private PlayerIntent AcceptedTape(in WorldTapeSegmentImage segment) =>
        (((m_passTapeSlot >= 0) && (segment.Actor == m_passTapeActor) && (segment.Intent == m_passTapeIntent)) ? m_passTapeAccepted : default);
    /// <summary>Reads a pressed value on a binary channel against the body's threshold for it.</summary>
    /// <param name="ordinal">The channel's ordinal.</param>
    /// <param name="value">The pressed value.</param>
    /// <returns><see langword="true"/> when the value reaches the threshold.</returns>
    internal bool HoldsBinary(int ordinal, FixedQ4816 value) => (value >= m_channelThresholds[ordinal]);
}
