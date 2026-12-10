using Puck.Commands;
using System.Text;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One tick's submitted input as an input hold remembers it.</summary>
/// <param name="HasIntent">Whether the participant submitted input that tick.</param>
/// <param name="Intent">The submitted movement intent.</param>
/// <param name="HeldChannels">The submitted held channels.</param>
/// <param name="PressTicks">The tick, plus one, of the earliest press the submission carried on each channel, zero for
/// none (<see cref="WorldPressImage"/>), so a held submission keeps when its presses were judged.</param>
/// <param name="PressOffsets">That press's seconds into its tick.</param>
[WireRecord]
public readonly partial record struct WorldSubmittedInput([WireSent] bool HasIntent, [WireSent] PlayerIntent Intent, [WireSent] PlayerIntent HeldChannels,
    [WireSent] PerChannel<ulong> PressTicks = default, [WireSent] PerChannel<Puck.Maths.FixedQ4816> PressOffsets = default);
/// <summary>Applies the authored and measured participant input holds before submitted input reaches body simulation.</summary>
public sealed class WorldInputHoldRuntime {
    private readonly int[] m_authored;
    private readonly bool[] m_equalized;
    private readonly ParticipantState[] m_participants;

    private int m_maximumSetter = -1;
    private WorldInputHoldSettings m_settings;

    public WorldInputHoldRuntime(WorldInputHoldSettings settings, int capacity) {
        m_participants = new ParticipantState[capacity];
        m_authored = new int[capacity];
        m_equalized = new bool[capacity];
        for (var index = 0; (index < m_participants.Length); index++) {
            m_participants[index] = new ParticipantState();
        }

        Reconfigure(settings: settings);
    }

    private bool IsParticipantOwnSubmission(in WorldAcceptedInput submission) =>
        ((submission.EntityIndex >= 0) && (submission.EntityIndex < m_participants.Length) &&
         (((submission.Principal.Kind == PrincipalKind.Seat) && (submission.Principal.Index == submission.EntityIndex)) ||
          ((submission.Principal.Kind == PrincipalKind.Peer) && (submission.Principal.Index == submission.EntityIndex))));

    public void Apply(WorldPopulation population) {
        var maximum = 0;

        m_maximumSetter = -1;

        for (var bodyIndex = 0; (bodyIndex < m_participants.Length); bodyIndex++) {
            var state = m_participants[bodyIndex];

            if (!state.Active) {
                continue;
            }

            state.Target = Math.Min(
                val1: m_settings.CeilingTicks,
                val2: Math.Max(
                    val1: m_authored[bodyIndex],
                    val2: state.Measured
                )
            );

            if (
                m_equalized[bodyIndex] &&
                (state.Target > maximum)
            ) {
                maximum = state.Target;
                m_maximumSetter = bodyIndex;
            }
        }

        for (var bodyIndex = 0; (bodyIndex < m_participants.Length); bodyIndex++) {
            var state = m_participants[bodyIndex];

            if (
                !state.Active ||
                (population.EntryBody(index: bodyIndex) is not { } body)
            ) {
                continue;
            }

            var target = (m_equalized[bodyIndex]
                ? maximum
                : state.Target
            );

            state.MoveApplied(
                target: target,
                lowerAfterTicks: m_settings.LowerAfterTicks
            );

            var current = body.TakeSubmittedInput();
            var selected = state.PushAndSelect(
                current: current,
                ticksAgo: state.Applied,
                ceilingTicks: m_settings.CeilingTicks
            );

            body.RestoreSubmittedInput(input: in selected);
        }
    }
    /// <summary>Captures every participant slot's live hold state.</summary>
    public WorldInputHoldCheckpoint Capture() {
        var participants = new WorldInputHoldParticipantCheckpoint[m_participants.Length];

        for (var index = 0; (index < m_participants.Length); index++) {
            participants[index] = m_participants[index].Capture();
        }

        return new WorldInputHoldCheckpoint(
            MaximumSetter: m_maximumSetter,
            Participants: participants
        );
    }
    public string Describe() {
        var result = new StringBuilder(value: "[world.input-holds:");
        var any = false;

        for (var bodyIndex = 0; (bodyIndex < m_participants.Length); bodyIndex++) {
            var state = m_participants[bodyIndex];

            if (!state.Active) {
                continue;
            }

            any = true;
            result.Append(value: ' ');
            result.Append(value: state.Principal.Describe());
            result.Append(value: " authored=");
            result.Append(value: m_authored[bodyIndex]);
            result.Append(value: " measured=");
            result.Append(value: state.Measured);
            result.Append(value: " applied=");
            result.Append(value: state.Applied);
            result.Append(value: (m_equalized[bodyIndex]
                ? " equalized"
                : " independent"));
            result.Append(value: ';');
        }

        if (!any) {
            result.Append(value: " none;");
        }

        result.Append(value: " maximum=");
        result.Append(value: ((m_maximumSetter >= 0)
            ? m_participants[m_maximumSetter].Principal.Describe()
            : "none"));
        result.Append(value: " ceiling=");
        result.Append(value: m_settings.CeilingTicks);
        result.Append(value: " lower-after=");
        result.Append(value: m_settings.LowerAfterTicks);
        result.Append(value: ']');

        return result.ToString();
    }
    public void ObserveMeasurement(in WorldAcceptedInput submission) {
        if (!IsParticipantOwnSubmission(submission: in submission)) {
            return;
        }

        var state = m_participants[submission.EntityIndex];

        if (
            state.Active &&
            (state.Principal == submission.Principal)
        ) {
            state.Measured = Math.Clamp(
                value: submission.MeasuredHoldTicks,
                min: 0,
                max: m_settings.CeilingTicks
            );
        }
    }
    public void PrepareParticipants(WorldPopulation population) {
        for (var bodyIndex = 0; (bodyIndex < m_participants.Length); bodyIndex++) {
            var state = m_participants[bodyIndex];

            if (!population.IsHumanOccupied(bodyIndex: bodyIndex)) {
                state.Reset();

                continue;
            }

            var principal = population.OccupantPrincipal(index: bodyIndex);

            if (
                !state.Active ||
                (state.Principal != principal)
            ) {
                state.Reset();
                state.Active = true;
                state.Principal = principal;
            }
        }
    }
    public void Reconfigure(WorldInputHoldSettings settings) {
        m_settings = settings;
        Array.Fill(
            array: m_authored,
            value: settings.DefaultTicks
        );
        Array.Fill(
            array: m_equalized,
            value: settings.EqualizeByDefault
        );

        foreach (var participant in settings.Participants) {
            if (((uint)participant.BodyIndex) >= ((uint)m_authored.Length)) {
                continue;
            }
            m_authored[participant.BodyIndex] = participant.Ticks;
            m_equalized[participant.BodyIndex] = participant.Equalized;
        }
    }
    public void Reset() {
        foreach (var participant in m_participants) {
            participant.Reset();
        }

        m_maximumSetter = -1;
    }
    /// <summary>Discards delayed samples from the old epoch and seeds only the authority's continuing baseline.</summary>
    public void InstallBarrier(int bodyIndex, PlayerIntent accepted, WorldChannelTable channels) {
        if ((((uint)bodyIndex) >= ((uint)m_participants.Length)) || !m_participants[bodyIndex].Active) { return; }
        var movement = accepted with { Channels = default };
        var held = default(PlayerIntent);

        for (var address = 0; (address < ChannelLimits.MaxChannels); address++) {
            if (!channels.IsDeclared(ordinal: address) || (channels.Shape(ordinal: address) == ChannelShape.Relative)) { continue; }
            if (channels.IsRole(ordinal: address)) { movement = movement.WithChannel(ordinal: address, value: accepted[address]); } else { held = held.WithChannel(ordinal: address, value: accepted[address]); }
        }
        m_participants[bodyIndex].InstallBaseline(baseline: new(HasIntent: true, HeldChannels: held, Intent: movement), ceilingTicks: m_settings.CeilingTicks);
    }
    /// <summary>Restores every participant slot's live hold state from a previously captured checkpoint.</summary>
    public void Restore(WorldInputHoldCheckpoint checkpoint) {
        ArgumentNullException.ThrowIfNull(argument: checkpoint);

        m_maximumSetter = checkpoint.MaximumSetter;

        var count = Math.Min(
            val1: checkpoint.Participants.Count,
            val2: m_participants.Length
        );

        for (var index = 0; (index < count); index++) {
            m_participants[index].Restore(checkpoint: checkpoint.Participants[index]);
        }
    }

    private const int HistoryCompactionFloor = WorldInputHoldSettings.HistoryCompactionFloor;

    /// <summary>The most entries a participant's history holds under the longest representable ceiling:
    /// <see cref="WorldInputHoldSettings.HistoryBound"/> of <see cref="WorldInputHoldSettings.MaxCeilingTicks"/>, the
    /// representable backstop a checkpoint reader admits before the history's own bytes bound it.</summary>
    public const int MaxHistory = ((2 * (WorldInputHoldSettings.MaxCeilingTicks + 1)) + HistoryCompactionFloor);

    private sealed class ParticipantState {
        private readonly List<WorldSubmittedInput> m_history = [];

        private int m_historyStart;
        private int m_lowerStableTicks;
        private int m_lowerTarget = -1;

        public bool Active { get; set; }
        public int Applied { get; private set; }
        public int Measured { get; set; }
        public Principal Principal { get; set; }
        public int Target { get; set; }

        public WorldInputHoldParticipantCheckpoint Capture() => new(
            Active: Active,
            Principal: Principal,
            Measured: Measured,
            Target: Target,
            Applied: Applied,
            LowerTarget: m_lowerTarget,
            LowerStableTicks: m_lowerStableTicks,
            HistoryStart: m_historyStart,
            History: [.. m_history]
        );
        public void MoveApplied(int target, int lowerAfterTicks) {
            if (target > Applied) {
                Applied = target;
                m_lowerTarget = -1;
                m_lowerStableTicks = 0;

                return;
            }
            if (target == Applied) {
                m_lowerTarget = -1;
                m_lowerStableTicks = 0;

                return;
            }

            if (target != m_lowerTarget) {
                m_lowerTarget = target;
                m_lowerStableTicks = 1;
            } else if (m_lowerStableTicks < lowerAfterTicks) {
                m_lowerStableTicks++;
            }

            if (m_lowerStableTicks >= lowerAfterTicks) {
                Applied--;
            }
        }
        public WorldSubmittedInput PushAndSelect(WorldSubmittedInput current, int ticksAgo, int ceilingTicks) {
            // Keep the same checkpoint history and compaction positions. A short history reserves its largest
            // extent before the first append; large authored holds still grow on demand instead of at admission.
            if (((uint)ceilingTicks) < HistoryCompactionFloor) {
                m_history.EnsureCapacity(capacity: (ceilingTicks + HistoryCompactionFloor + 1));
            }
            m_history.Add(item: current);

            while ((((long)m_history.Count) - m_historyStart) > (((long)ceilingTicks) + 1L)) {
                m_historyStart++;
            }

            var selectedIndex = ((m_history.Count - 1) - ticksAgo);
            var selected = ((selectedIndex >= m_historyStart)
                ? m_history[selectedIndex]
                : default
            );

            if (
                (m_historyStart >= HistoryCompactionFloor) &&
                (m_historyStart >= (m_history.Count / 2))
            ) {
                m_history.RemoveRange(
                    count: m_historyStart,
                    index: 0
                );
                m_historyStart = 0;
            }

            return selected;
        }
        public void Reset() {
            Active = false;
            Principal = default;
            Measured = 0;
            Target = 0;
            Applied = 0;
            m_lowerTarget = -1;
            m_lowerStableTicks = 0;
            m_history.Clear();
            m_historyStart = 0;
        }
        public void InstallBaseline(WorldSubmittedInput baseline, int ceilingTicks) {
            m_history.Clear();
            m_historyStart = 0;
            m_history.EnsureCapacity(capacity: checked((ceilingTicks + 1)));
            for (var index = 0; (index <= ceilingTicks); index++) { m_history.Add(item: baseline); }
        }
        public void Restore(WorldInputHoldParticipantCheckpoint checkpoint) {
            Active = checkpoint.Active;
            Principal = checkpoint.Principal;
            Measured = checkpoint.Measured;
            Target = checkpoint.Target;
            Applied = checkpoint.Applied;
            m_lowerTarget = checkpoint.LowerTarget;
            m_lowerStableTicks = checkpoint.LowerStableTicks;
            m_historyStart = checkpoint.HistoryStart;
            m_history.Clear();
            m_history.AddRange(collection: checkpoint.History);
        }
    }
}
