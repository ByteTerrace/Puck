using Puck.Commands;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>The authority's followed rows (<see cref="WorldStateFollow"/>): each holds a row of a world this one
/// observes, and is written only by its adoption here.</summary>
/// <remarks>
/// <para>The invariant is one value with one writer, read alike every tick: at each tick this authority steps, a
/// followed row reads exactly what its leader's row reads at the leader's tick that stands beside it (that tick less the
/// delay, for a delayed follow), between adoptions as at them. An adoption writes the leader's whole line, not a sample
/// of it: the leader's advance and envelope into the row's declaration, and the leader's base and epoch carried onto
/// this authority's engine ticks (<see cref="StateAdvance.TryCarry"/>), so the two lines read alike with no further
/// write until the leader writes or changes its rate. The one place that enforces it is <see cref="AdoptFollows"/>,
/// which runs at the host boundary that resolves neighbours, where no authority holds a tick: it compares the row with
/// the leader at the engine tick the step about to run reads and writes at, exactly, and where they differ writes the
/// leader's line through the taped mutation door as the world's own program, so the tick about to step reads it, a
/// replay drive re-applies it from the tape, and every reader of the row (rules, the clock it keys, every recipient's
/// delivery and anchor) reads the leader's value. Every other writer is refused at the cell doors by name.</para>
/// <para>Two lines are adopted otherwise, and still read alike every tick, because the comparison runs every tick: a
/// line no row of this world can carry (a clock nested on another of the leader's rows, a cycle, an easing) is adopted
/// as a still value at each tick it moves, and a line this authority's clock is too young to carry exactly (the carry's
/// anchor stands before its first engine tick) is adopted at the tick's value and carried exactly at the first
/// boundary that can.</para>
/// <para>A followed destination this world also neighbours reads the adjacency's own observation; any other is
/// observed once, as a session, for as long as a row follows it and something runs it. A follow starts no leader
/// unless the leader's destinations row starts for reads (<see cref="WorldDestination.Starts"/>); while none runs, the
/// row holds the line it last adopted, or its authored one.</para>
/// </remarks>
public sealed partial class WorldAdjacencyFields {
    private readonly Dictionary<string, FollowLease> m_followLeases = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, FollowState> m_follows = new(comparer: StringComparer.Ordinal);

    // Where a followed row stands against its leader: the leader it was measured against, the leader's ticks ahead of
    // this authority's (fixed at each adoption), the tick and delivery it was last compared at (a boundary that meets both
    // again has nothing new, and an adoption it wrote has yet to drain), the one refusal narrated for a delivery it cannot
    // adopt, and the line last adopted at a tick's value because this authority's clock could not carry it yet. The
    // leader, the measure, the lines and the queue decide what the row reads next, so the row's checkpoint slice carries
    // them (CaptureFollows, PrepareFollows); the comparison and the narration are re-derived at the next boundary.
    private sealed class FollowState(FollowLeader leader) {
        public readonly FollowLeader Leader = leader;
        public bool Adopted;
        public long LeaderAhead;
        public ulong ComparedTick = ulong.MaxValue;
        public ulong ComparedDelivery = ulong.MaxValue;
        public string? Narrated;
        public FollowLine? Inexact;
        // A delayed follow's lines in flight, oldest first, each with the tick it arrives at, and the last line observed.
        public Queue<(ulong DueTick, FollowLine Line)>? InFlight;
        public FollowLine? Observed;
    }

    // The leader a followed row is read from: the instance or remote authority name and the generation it answers under,
    // the identity a lease or an adjacency handle holds.
    private readonly record struct FollowLeader(string InstanceName, ulong GenerationId);

    // The leader's line as one boundary reads it: its stored base and epoch on the leader's engine ticks, the advance and
    // envelope a row of this world carries it with (no advance for a line that holds still, or one moved by a trait no
    // row here can carry, which Uncarried marks), the leader's value at the tick standing beside the one it is adopted
    // at, and how far the leader's engine ticks stand ahead of this authority's there.
    private readonly record struct FollowLine(long Base, long Epoch, StateAdvance? Advance, bool Uncarried, long? Min, long? Max, long Value, Int128 Shift) {
        // Whether another reading stands on this line: the same base, epoch, rate and envelope, and, for a line moved by
        // a trait no row here carries, the same value.
        public bool Same(FollowLine other) => ((Base == other.Base) && (Epoch == other.Epoch) && Equals(objA: Advance, objB: other.Advance) &&
            (Uncarried == other.Uncarried) && (Min == other.Min) && (Max == other.Max) && (!Uncarried || (Value == other.Value)));

        // A carried advance is never nested (Adopt keeps only one that is not), so its rate is all it holds.
        public WorldFollowLineCheckpoint Capture() => new(
            AdvanceDenominator: (Advance?.PerSecondDenominator ?? 0L),
            AdvanceNumerator: Advance?.PerSecondNumerator,
            Base: Base,
            Epoch: Epoch,
            Max: Max,
            Min: Min,
            Shift: unchecked((UInt128)Shift),
            Uncarried: Uncarried,
            Value: Value
        );

        public static FollowLine Restore(WorldFollowLineCheckpoint line) {
            if ((line.AdvanceNumerator is not null) ? (line.AdvanceDenominator <= 0L) : (line.AdvanceDenominator != 0L)) {
                throw new ArgumentException(message: "a followed row's checkpointed line carries an advance with no positive denominator, or a denominator with no advance", paramName: nameof(line));
            }
            return new FollowLine(
                Advance: ((line.AdvanceNumerator is { } numerator)
                    ? new StateAdvance(PerSecondNumerator: numerator, PerSecondDenominator: line.AdvanceDenominator)
                    : null),
                Base: line.Base,
                Epoch: line.Epoch,
                Max: line.Max,
                Min: line.Min,
                Shift: unchecked((Int128)line.Shift),
                Uncarried: line.Uncarried,
                Value: line.Value
            );
        }
    }

    /// <summary>The most values one delayed follow holds in flight. A leader that writes more often than that inside
    /// one delay has its newest value replaced, so the follower still ends on the leader's last value and still
    /// never reads one early.</summary>
    public const int MaxFollowValuesInFlight = 256;
    private sealed record FollowLease(string InstanceName, ulong GenerationId, WorldSessionMirror Mirror, IDisposable Lease) : IDisposable {
        public void Dispose() => Lease.Dispose();
    }

    // Brings every followed row of the source authority to its leader's latest delivery. A boundary read: it attaches
    // observations through the host and reads the source's live arena.
    private void AdoptFollows(WorldInstance source) {
        var server = source.Server;
        var definition = server.Configuration;
        var followed = false;

        var rows = definition.State;
        for (var index = 0; index < rows.Count; index++) {
            var row = rows[index];
            if (row?.Follows is not { } follows) { continue; }

            followed = true;
            if (source.Tape?.DriveProgress is not null) { continue; }
            if (FollowMirror(source: source, destination: follows.Destination, leader: out var leader) is not { } mirror) { continue; }
            Adopt(answering: leader, server: server, definition: definition, row: row, follows: follows, mirror: mirror);
        }
        if (!followed && (m_followLeases.Count > 0)) { ReleaseFollows(); }
    }

    private void Adopt(WorldServer server, WorldDefinition definition, WorldStateRow row, WorldStateFollow follows, WorldSessionMirror mirror, FollowLeader answering) {
        var name = row.Name.Value;
        // Where the row stood against another leader means nothing against this one: an adjacency's handle replaced, or a
        // restore that finds another leader answering, measures afresh.
        var state = ((m_follows.GetValueOrDefault(key: name) is { } held) && (held.Leader == answering))
            ? held
            : (m_follows[name] = new FollowState(leader: answering));
        var delivered = mirror.Tick;

        if ((mirror.SnapshotRevision < 1) || (mirror.TickWidthTicks == 0UL) || (definition.SimulationRateHz <= 0)) { return; }

        var tick = server.NextInputTick;

        if ((state.ComparedTick == tick) && (state.ComparedDelivery == delivered)) { return; }
        state.ComparedTick = tick;
        state.ComparedDelivery = delivered;
        WorldFederationWork.Process.Add(kind: WorldFederationWork.FollowReads, amount: 1L);
        // The engine tick the step about to run completes at, which its drain writes and its rules read at.
        var step = FixedTickConversion.PerRate(ratePerSecond: ((uint)definition.SimulationRateHz));
        var engineTick = (server.CompletedEngineTicks + step);
        var leaderTick = (state.Adopted ? (((long)tick) + state.LeaderAhead) : (((long)delivered) + 1L));
        var leaderRow = follows.LeaderRow(row: name);

        if (!TryReadLeader(mirror: mirror, row: leaderRow, tick: leaderTick, value: out var leader)) {
            NarrateFollow(state: state, text: $"'{name}' follows row '{leaderRow}' of '{follows.Destination}', which its delivery does not disclose");
            return;
        }
        if (leader.Kind != row.Kind) {
            NarrateFollow(state: state, text: $"'{name}' is a {StateSpelling.Kind(kind: row.Kind)} row and follows row '{leaderRow}' of '{follows.Destination}', a {StateSpelling.Kind(kind: leader.Kind)} row");
            return;
        }
        state.Narrated = null;

        // An affine advance is carried; a nested one runs on a row of the leader's own world, and a cycle or an easing
        // is a trait a followed row does not take, so this row holds still between the ticks such a line moves at. A
        // Bool leader holds no clock and is a still line at its value.
        var shift = (LeaderEngineTick(mirror: mirror, tick: leaderTick) - engineTick);
        var line = (mirror.TryReadDeliveredClock(cell: out var clock, rowName: leaderRow)
            ? new FollowLine(
                Advance: ((clock.Advance is { IsNested: false } advance) ? advance : null),
                Base: clock.Base,
                Epoch: clock.EpochEngineTick,
                Max: clock.Row.Max,
                Min: clock.Row.Min,
                Shift: shift,
                Uncarried: ((clock.Advance is { IsNested: true }) || (clock.Row.Cycle is not null) || (clock.Row.Dynamics is not null)),
                Value: leader.Raw
            )
            : new FollowLine(Advance: null, Base: leader.Raw, Epoch: 0L, Max: row.Max, Min: row.Min, Shift: shift, Uncarried: false, Value: leader.Raw));

        if (follows.DelaySeconds > 0m) {
            AdoptDelayed(definition: definition, engineTick: engineTick, follows: follows, leaderTick: leaderTick, line: line, row: row, server: server, state: state, step: step, tick: tick);
            return;
        }
        if (state.Adopted && CarriesDeclaration(line: line, row: row) && WorldStateReader.TryReadEasedValue(
            arena: server.Arena,
            definition: definition,
            engineTick: engineTick,
            key: null,
            row: out _,
            rowName: name,
            tick: tick,
            value: out var local
        ) && local.HasValue && (local.Raw == leader.Raw)) {
            CarryInexact(engineTick: engineTick, row: row, server: server, state: state);
            return;
        }

        state.Adopted = true;
        state.LeaderAhead = (leaderTick - ((long)tick));
        AdoptLine(engineTick: engineTick, line: line, row: row, server: server, state: state);
    }

    // A delayed follow. The invariant: the row never reads a line earlier than its delay after this authority observed
    // the leader on it, and lines arrive in the order the leader took them. Both hold here and nowhere else: an observed
    // line joins the back of the queue with its arrival tick, and only the front of the queue is ever adopted. A new
    // line is told from the leader's own advance by comparing lines, which a write moves and an advance does not.
    private void AdoptDelayed(WorldServer server, WorldDefinition definition, WorldStateRow row, WorldStateFollow follows, FollowState state, ulong tick, ulong engineTick, ulong step, long leaderTick, FollowLine line) {
        var inFlight = (state.InFlight ??= new Queue<(ulong DueTick, FollowLine Line)>());

        if ((state.Observed is not { } seen) || !seen.Same(other: line)) {
            var due = (tick + Math.Max(val1: 1UL, val2: FixedTickConversion.DurationTicks(ratePerSecond: ((ulong)definition.SimulationRateHz), seconds: follows.DelaySeconds)));

            // The leader's ticks ahead of this authority's are fixed at each observation, as an undelayed adoption
            // fixes them, so later boundaries read the leader at the tick that stands beside this one.
            state.Adopted = true;
            state.LeaderAhead = (leaderTick - ((long)tick));
            state.Observed = line;
            if (inFlight.Count >= MaxFollowValuesInFlight) {
                // The queue is full: the newest line in flight gives way to this one, keeping its arrival tick.
                var held = inFlight.ToArray();

                inFlight.Clear();
                for (var index = 0; (index < (held.Length - 1)); index++) { inFlight.Enqueue(item: held[index]); }
                due = held[^1].DueTick;
                WorldFederationWork.Process.Add(kind: WorldFederationWork.FollowDelayOverflows, amount: 1L);
            }
            // The line arrives when this authority's engine tick stands the delay further on, beside the same leader tick.
            inFlight.Enqueue(item: (due, line with { Shift = (line.Shift - (((Int128)(due - tick)) * step)) }));
            WorldFederationWork.Process.Add(kind: WorldFederationWork.FollowDelayed, amount: 1L);
        }

        var arrived = false;

        while ((inFlight.Count > 0) && (inFlight.Peek().DueTick <= tick)) {
            AdoptLine(engineTick: engineTick, line: inFlight.Dequeue().Line, row: row, server: server, state: state);
            arrived = true;
        }
        if (!arrived) { CarryInexact(engineTick: engineTick, row: row, server: server, state: state); }
    }

    // Writes a leader's line into the row as one taped record: the leader's advance and envelope when the row's
    // declaration does not carry them, and the line's base and epoch carried onto this authority's engine ticks, or,
    // where it cannot be carried exactly, the leader's value standing at the engine tick the write applies at.
    private static void AdoptLine(WorldServer server, WorldStateRow row, FollowState state, FollowLine line, ulong engineTick) {
        var name = row.Name.Value;
        WorldMutation write;

        if ((line.Advance is { } advance) &&
            advance.TryCarry(baseValue: line.Base, carriedBase: out var carriedBase, carriedEpoch: out var carriedEpoch, epochEngineTick: line.Epoch, kind: row.Kind, notAfter: engineTick, shift: line.Shift)) {
            write = new WorldMutation.UpsertStateCell(EpochEngineTick: carriedEpoch, Key: StateRow.SlotKey.Value, Kind: WorldDocumentWriteKind.Set, Principal: Principal.World, Row: name, Value: carriedBase);
            state.Inexact = null;
        } else {
            write = new WorldMutation.UpsertStateCell(Key: StateRow.SlotKey.Value, Kind: WorldDocumentWriteKind.Set, Principal: Principal.World, Row: name, Value: line.Value);
            state.Inexact = ((line.Advance is { PerSecondNumerator: not 0L }) ? line : null);
        }
        if (!CarriesDeclaration(line: line, row: row)) {
            write = new WorldMutation.Batch(
                Mutations: [new WorldMutation.UpsertStateRow(Principal: Principal.World, Row: (row with { Advance = line.Advance, Max = line.Max, Min = line.Min })), write],
                Principal: Principal.World
            );
        }
        WorldFederationWork.Process.Add(kind: WorldFederationWork.FollowAdoptions, amount: 1L);
        server.AdoptFollowed(mutation: write);
    }

    // Carries the line last adopted at a tick's value exactly, once this authority's clock reaches the anchor the carry
    // needs, so the row stops slipping a unit of its accumulation's floor behind the leader's.
    private static void CarryInexact(WorldServer server, WorldStateRow row, FollowState state, ulong engineTick) {
        if ((state.Inexact is not { Advance: { } advance } line) ||
            !advance.TryCarry(baseValue: line.Base, carriedBase: out _, carriedEpoch: out _, epochEngineTick: line.Epoch, kind: row.Kind, notAfter: engineTick, shift: line.Shift)) {
            return;
        }
        AdoptLine(engineTick: engineTick, line: line, row: row, server: server, state: state);
    }

    // Whether the row's declaration moves it along the line's rate and clamps it into the line's envelope.
    private static bool CarriesDeclaration(WorldStateRow row, FollowLine line) =>
        (Equals(objA: row.Advance, objB: line.Advance) && (row.Min == line.Min) && (row.Max == line.Max));

    // The leader's engine tick at one of its simulation ticks, counted from its latest delivery in its own tick's width:
    // a sampled stream's interval between deliveries spans many ticks, and a paused edit's spans none.
    private static Int128 LeaderEngineTick(WorldSessionMirror mirror, long tick) =>
        (((Int128)mirror.EngineTick) + ((((Int128)tick) - mirror.Tick) * mirror.TickWidthTicks));

    // Reads the leader's row at one of its ticks, by its own trait from its latest delivery.
    private static bool TryReadLeader(WorldSessionMirror mirror, string row, long tick, out CellValue value) {
        var engine = LeaderEngineTick(mirror: mirror, tick: tick);

        if ((tick < 0L) || (engine < 0)) {
            value = default;
            return false;
        }
        return mirror.TryReadDelivered(rowName: row, tick: ((ulong)tick), engineTick: ((ulong)engine), value: out value);
    }

    // The observation a followed destination is read through: an adjacency's own when this world neighbours it, else
    // one held for the follows, attached at this boundary. A leader nothing runs is not started for a follow unless its
    // destinations row starts for reads (WorldDestination.Starts): the row holds the line it last adopted, or its
    // authored one, and the observation of a leader that stopped is let go.
    private WorldSessionMirror? FollowMirror(WorldInstance source, string destination, out FollowLeader leader) {
        foreach (var handle in m_handles.Values) {
            if (string.Equals(a: handle.Identity.Destination, b: destination, comparisonType: StringComparison.Ordinal)) {
                leader = new FollowLeader(GenerationId: handle.Identity.GenerationId, InstanceName: handle.Identity.InstanceName);
                return handle.Mirror;
            }
        }
        if (!m_instances.TryResolveObservedProjection(source, destination, out var instanceName, out var generation,
            out var definition, out var attach, out var pending, out _) || (definition is null) || (attach is null)) {
            if (!pending) { ForgetLeader(source: source, destination: destination); }
            m_followAdmitting |= pending;
            leader = default;
            return null;
        }
        leader = new FollowLeader(GenerationId: generation, InstanceName: instanceName);
        if (m_followLeases.TryGetValue(key: destination, value: out var held)) {
            if ((held.InstanceName == instanceName) && (held.GenerationId == generation)) { return held.Mirror; }
            ForgetLeader(source: source, destination: destination);
        }

        var mirror = new WorldSessionMirror(placeholder: definition);
        var lease = new FollowLease(InstanceName: instanceName, GenerationId: generation, Mirror: mirror, Lease: attach(mirror));

        m_followLeases.Add(key: destination, value: lease);
        return mirror;
    }

    // Whether a leader a followed row reads is still being admitted, set by the boundary reads FollowsPrimed makes.
    private bool m_followAdmitting;

    // Whether every leader a followed row reads, and that answers, has delivered its first snapshot: a restored row held
    // back from stepping (WorldInstance.AwaitingMirrors) waits for its leaders as for its neighbours, so the first tick it
    // steps reads its leaders where the run it was captured from read them. A boundary read, as AdoptFollows is.
    private bool FollowsPrimed(WorldInstance source) {
        m_followAdmitting = false;
        foreach (var row in source.Server.Configuration.State) {
            if ((row?.Follows is { } follows) &&
                (FollowMirror(source: source, destination: follows.Destination, leader: out _) is { SnapshotRevision: < 1 })) {
                return false;
            }
        }
        return !m_followAdmitting;
    }

    // Captures where each followed row stands against its leader, ordinal by row, for the row's checkpoint slice.
    internal IReadOnlyList<WorldFollowCheckpoint> CaptureFollows() {
        var rows = new List<WorldFollowCheckpoint>(capacity: m_follows.Count);

        foreach (var (name, state) in m_follows) {
            rows.Add(item: new WorldFollowCheckpoint(
                Adopted: state.Adopted,
                InFlight: ((state.InFlight is { } inFlight)
                    ? [.. inFlight.Select(selector: static line => new WorldFollowArrivalCheckpoint(DueTick: line.DueTick, Line: line.Line.Capture()))]
                    : []),
                Inexact: state.Inexact?.Capture(),
                LeaderAhead: state.LeaderAhead,
                LeaderGeneration: state.Leader.GenerationId,
                LeaderInstance: state.Leader.InstanceName,
                Observed: state.Observed?.Capture(),
                Row: name
            ));
        }
        rows.Sort(comparison: static (a, b) => string.CompareOrdinal(strA: a.Row, strB: b.Row));
        return rows;
    }

    // Builds the follow states a checkpoint slice carried, refusing one that names no followed row of the definition,
    // repeats a row, or holds its lines in flight out of arrival order, and returns what installs them, replacing where
    // every followed row stood. Nothing is installed until the caller runs it, so a refusal here, or of another part of
    // the slice, leaves the row as it was. The leases stay: the next boundary reads each leader, and a row whose leader
    // answers under another identity measures afresh (Adopt).
    internal Action PrepareFollows(WorldDefinition definition, IReadOnlyList<WorldFollowCheckpoint> rows) {
        var prepared = new Dictionary<string, FollowState>(comparer: StringComparer.Ordinal);

        foreach (var row in rows) {
            if (
                (WorldDefinitionRows.FindStateRow(rows: definition.State, name: row.Row)?.Follows is null) ||
                prepared.ContainsKey(key: row.Row)
            ) {
                throw new ArgumentException(message: $"followed row '{row.Row}' is not a followed row of this world, or repeats", paramName: nameof(rows));
            }

            var inFlight = new Queue<(ulong DueTick, FollowLine Line)>(capacity: row.InFlight.Count);
            var due = 0UL;

            foreach (var arrival in row.InFlight) {
                if (arrival.DueTick < due) {
                    throw new ArgumentException(message: $"followed row '{row.Row}' holds its lines in flight out of arrival order", paramName: nameof(rows));
                }
                due = arrival.DueTick;
                inFlight.Enqueue(item: (arrival.DueTick, FollowLine.Restore(line: arrival.Line)));
            }
            prepared[row.Row] = new FollowState(leader: new FollowLeader(GenerationId: row.LeaderGeneration, InstanceName: row.LeaderInstance)) {
                Adopted = row.Adopted,
                InFlight = ((inFlight.Count > 0) ? inFlight : null),
                Inexact = ((row.Inexact is { } inexact) ? FollowLine.Restore(line: inexact) : null),
                LeaderAhead = row.LeaderAhead,
                Observed = ((row.Observed is { } observed) ? FollowLine.Restore(line: observed) : null),
            };
        }
        return () => {
            m_follows.Clear();
            foreach (var (name, state) in prepared) {
                m_follows[name] = state;
            }
        };
    }

    // Lets go of the observation held onto a leader that stopped or was replaced, and of where each row following it
    // stood against it: another leader's ticks stand elsewhere, so the next adoption measures them afresh, and a delayed
    // follow's lines in flight from the leader that went are dropped, the row holding the line it last adopted.
    private void ForgetLeader(WorldInstance source, string destination) {
        if (!m_followLeases.Remove(key: destination, value: out var held)) { return; }
        held.Dispose();
        foreach (var row in source.Server.Configuration.State) {
            if (string.Equals(a: row?.Follows?.Destination, b: destination, comparisonType: StringComparison.Ordinal)) { _ = m_follows.Remove(key: row!.Name.Value); }
        }
    }

    private void NarrateFollow(FollowState state, string text) {
        if (string.Equals(a: state.Narrated, b: text, comparisonType: StringComparison.Ordinal) || !m_instances.Narration.HasNarrationSink) { return; }
        state.Narrated = text;
        m_instances.Narration.Narrate(channel: "world.follows", text: $"[world.follows: {m_sourceInstanceName}: {text}; the row keeps its own value]");
    }

    private void ReleaseFollows() {
        foreach (var lease in m_followLeases.Values) { lease.Dispose(); }
        m_followLeases.Clear();
        m_follows.Clear();
    }
}
