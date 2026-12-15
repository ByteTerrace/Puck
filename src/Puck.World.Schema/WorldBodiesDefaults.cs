using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.World.Protocol;

namespace Puck.World;

/// <summary>Whether a local seat activates automatically at boot (<see cref="Eager"/>) or waits for a claim
/// (<see cref="OnDemand"/>) — the per-seat authored policy <see cref="WorldBodiesDefaults.SeatActivation"/>
/// declares. Both doors converge on the identical <c>Server.WorldPopulation.ActivateSeat</c> call through the same
/// <c>SessionRequest.Join</c>/<c>WorldServer.ApplySession</c> session-join seam regardless of which policy admitted
/// the seat — a seat activated on demand (<c>player.join</c>, or a controller's own hot-plug first touch via
/// <c>Client.PlayerRoster.ResolveDeviceSlot</c>) is indistinguishable from one activated at boot the instant it is
/// active.</summary>
[JsonConverter(typeof(StrictEnumConverter<SeatActivationPolicy>))]
public enum SeatActivationPolicy : byte {
    /// <summary>The seat's body is minted at boot, mirroring a session join for it immediately.</summary>
    Eager,

    /// <summary>The seat stays empty at boot; its body is minted the first time something claims it. Every seat a world
    /// does not author is on demand.</summary>
    OnDemand,
}
/// <summary>The built-in session census. Local players occupy the split-screen seats; a remote human takes the body
/// and arrives where <see cref="Arrivals"/> says, while <see cref="Distribution"/> places only the bodies the world itself
/// simulates. Every field except
/// <see cref="NetworkPlayers"/> and <see cref="ReconnectGraceSeconds"/> is optional; the resolved (non-"Raw")
/// property of each field's own name states its ABSENT semantics. Every local seat, the first included, may start
/// on demand (an attract mode, a title screen that waits for a press). <see cref="NetworkPlayers"/> is the admission cap on remote humans (the owner's ruling): it counts the
/// remote humans an instance admits and never a census bot, inhabitant or companion, which cost a body slot and
/// nothing against the cap. <see cref="ReconnectGraceSeconds"/>: how long a disconnected body stays parked — retained in the
/// sim/collider set at its last pose, still counted <c>IsHumanOccupied</c> — before <see cref="Reconnect"/>'s expiry
/// acts on it (a network player's grants go at the disconnect itself). <c>0</c> disables the grace window outright: a
/// disconnect tears the body down immediately, the pre-park behavior. A positive value authored against a world
/// whose <see cref="WorldDefinition.SimulationRateHz"/> is 0 parks the body forever — there is no tick mapping for a
/// world that never advances, so the grace never runs out (never, not immediately and not zero; see
/// <see cref="CompiledTickDuration"/>). Authored in seconds — a physical unit, not a tick count, so a world's rate
/// can change without silently retuning this window — and compiled once to
/// <see cref="WorldDefinition.PopulationReconnectGraceTicks"/> via <see cref="WorldSimulationTickConversion"/>. Read
/// once at construction/rebuild, like the rest of this section (<c>SetPopulationDefaults</c>'s own timing class) —
/// a live edit takes effect on the next disconnect, never retroactively on an already-parked body. See
/// <c>Server.WorldPopulation</c>'s park-with-grace remarks and the <c>$parked:&lt;bodyRef&gt;</c> reserved rule
/// channel (<see cref="WorldRuleFacts.ParkedPrefix"/>) that reads a parked body's remaining count.</summary>
/// <remarks><c>capacityRow</c> is the census's authored-randomness facet, or <see langword="null"/> for an
/// ordinary literal <see cref="CapacityRaw"/>. A boot-only site (<see cref="WorldDrawSites.PopulationCapacity"/>):
/// settled into <see cref="CapacityRaw"/> and narrated exactly like
/// <c>host.backendRow</c>. The census is not bounded by the capacity ceiling alone — the seat floor,
/// <see cref="NetworkPlayers"/>, and every authored body index bound against capacity each refuse some censuses —
/// so admission settles every outcome the named row's source can draw into a candidate and puts each through the
/// whole document validator, and a source spanning more than <see cref="WorldBodiesLimits.MaxDrawnCensusOutcomes"/>
/// refuses by name. The roll therefore cannot decide whether the world boots. <see cref="Disclosure"/> is the
/// per-observer snapshot disclosure policy (default null = <see cref="WorldObserverDisclosure.Default"/>,
/// disclose-all) — read through <see cref="ObserverDisclosure"/>, applied at the output hub's sink boundary, never
/// inside the tick, so it changes what an observer is told and never what the simulation computes.
/// <see cref="SeatPose"/> is the shared initial pose when seats have no named spawn assignment.
/// <see cref="SleepAfterSeconds"/>: the idle floor, in seconds that land on a whole engine tick, before a non-seat
/// body's motion program and contact solve are skipped — see <c>Server.WorldBody</c>'s own sleep remarks.</remarks>
public readonly record struct WorldBodiesDefaults(
    // ABSENT semantics below hold for every raw field: the document declares only what it wants to state; a raw
    // field's resolved sibling property (same name, no "Raw" suffix) is what every consumer reads.
    [property: JsonPropertyName("localSeats"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? LocalSeatsRaw = null,
    [property: JsonPropertyName("seatActivation"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SeatActivationPolicy>? SeatActivationRaw = null,
    int NetworkPlayers = 0,
    [property: JsonPropertyName("defaultPeerSource"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IntentSource? DefaultPeerSourceRaw = null,
    [property: DocumentName(WorldNameKind.SpawnPoint, WorldNameRole.Names)]
    [property: JsonPropertyName("seatSpawns"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? SeatSpawnsRaw = null,
    [property: JsonPropertyName("distribution"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldDistribution? DistributionRaw = null,
    [property: JsonPropertyName("peerVariation"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPopulationVariation? PeerVariationRaw = null,
    [property: JsonPropertyName("seatVariation"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPopulationVariation? SeatVariationRaw = null,
    [property: JsonPropertyName("peerColors"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSequence? PeerColorsRaw = null,
    [property: JsonPropertyName("capacity"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CapacityRaw = null,
    float ReconnectGraceSeconds = 0f,
    // OPTIONAL — reads the census from a scalar kind=Int state row's slot at boot, AFTER row first-fills, so a
    // Boot-drawn row IS the drawn census: the draw facet lives on the ROW, this site only reads it. Re-resolved on
    // every fresh load; the row itself is the persisted evidence of what was drawn.
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)]
    [property: JsonPropertyName("capacityRow"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CapacityRow = null,
    // OPTIONAL per-observer snapshot disclosure. Null resolves to WorldObserverDisclosure.Default (disclose-all),
    // which is what every world authoring none delivers.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldObserverDisclosure? Disclosure = null,
    // OPTIONAL — names a state.body Counter register carrying each body's own live scale multiplier, with a Range
    // envelope the validator requires (the world's own scale envelope: positive, no greater than
    // authoring.maxPlacementScale). Absent (the default) leaves every body's Scale at FixedQ4816.One forever, at no
    // per-tick cost. The register is the body's own state, so a body's size goes where the body goes: a crossing to
    // another world carries it with the body (the destination reads it through the register it declares under the
    // same name), a checkpoint restores it, and a replay moves it at the same tick. WorldPopulation.SyncBodyScale
    // resolves it once a tick after the world rules, at the install choke points, and when a crossing lands.
    [property: DocumentText("a per-body scale register")]
    [property: JsonPropertyName("scale"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Scale = null,
    // Seconds, a whole number of engine ticks (FixedTickConversion.TryDurationEngineTicksExact): a body's own idle
    // floor before its motion program and contact solve stop running. 0 (the default) means never sleep.
    decimal SleepAfterSeconds = 0m,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSeatSpawnPose? SeatPose = null,
    [property: DocumentText("a per-body clock rate counter")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LocalTimeRate = null,
    // OPTIONAL — the most bodies the author expects to move on one tick of play: what the rule price charges a rule
    // that reads each body's own pose, since only a body that moved is judged again. It prices the realistic tick and
    // limits nothing: a tick on which more move spreads its firings over the ticks after it.
    [property: JsonPropertyName("movingBodies"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MovingBodiesRaw = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldArrivals? Arrivals = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldReconnect? Reconnect = null
) {
    /// <summary>Longest admitted grace period for reconnecting in simulation seconds.</summary>
    public const float MaximumReconnectGraceSeconds = 600f;

    /// <summary>Whether the two populations agree on everything except the grace period for
    /// future disconnects. Deserialization can have replaced otherwise identical lists.</summary>
    /// <param name="other">The other population.</param>
    /// <returns>Whether every other authored member has the same document form.</returns>
    public bool SameExceptReconnectGrace(WorldBodiesDefaults other) => WorldJsonContext.Default.SameForm(
        this with { ReconnectGraceSeconds = 0f }, other with { ReconnectGraceSeconds = 0f });

    /// <summary>Gets what a reconnect resumes and what a lapsed park does — <see cref="Reconnect"/>, or
    /// <see cref="WorldReconnect.Neutral"/> when the world authors none.</summary>
    [JsonIgnore]
    public WorldReconnect ReconnectPolicy => (Reconnect ?? WorldReconnect.Neutral);
    /// <summary>Gets the most bodies expected to move on one tick of play, at most <see cref="Capacity"/> — ABSENT
    /// resolves to <see cref="Capacity"/>, every body moving.</summary>
    [JsonIgnore]
    public int MovingBodies => Math.Clamp(value: (MovingBodiesRaw ?? Capacity), min: 0, max: Math.Max(val1: 0, val2: Capacity));
    /// <summary>Gets the total authoritative body capacity, including reserved local seats — ABSENT resolves to
    /// <see cref="LocalSeats"/> plus <see cref="NetworkPlayers"/> (no simulated peers beyond the seats the document
    /// actually declares). While a <see cref="CapacityRow"/> read is PENDING (pre-resolve validation, before the boot
    /// resolver settles the row into <see cref="CapacityRaw"/>) this reads <see cref="WorldBodiesLimits.UnsettledCapacity"/>,
    /// so capacity-bounded checks stay permissive exactly once and exact on the post-resolve revalidation.</summary>
    [JsonIgnore]
    public int Capacity => (CapacityRaw ?? ((CapacityRow is not null)
        ? WorldBodiesLimits.UnsettledCapacity
        : (LocalSeats + NetworkPlayers)));
    /// <summary>Gets the inert census — zero local seats, zero capacity, no simulated peers.</summary>
    public static WorldBodiesDefaults Default { get; } = new();
    /// <summary>Gets the boot intent-source template every network stand-in wakes on — ABSENT resolves to
    /// <see cref="IntentSource.Idle"/>.</summary>
    [JsonIgnore]
    public IntentSource DefaultPeerSource => (DefaultPeerSourceRaw ?? IntentSource.Idle);
    /// <summary>Gets how simulated peers are distributed at spawn — ABSENT resolves to a degenerate zero-radius disc
    /// (inert: no simulated peer exists to place unless <see cref="CapacityRaw"/> is authored past the local/network
    /// seat count).</summary>
    [JsonIgnore]
    public WorldDistribution Distribution => (DistributionRaw ?? WorldDistribution.Default);
    /// <summary>Gets the number of reserved local-seat slots this world declares (0..the host's seat ceiling,
    /// <see cref="WorldBodiesLimits.LocalSeatCount"/>) — ABSENT resolves to <see cref="SeatSpawnsRaw"/>'s row
    /// count when authored, else 0. This is the document's own declaration; every "exactly N local seats" rule
    /// (seat activation count, seat spawn count, the census floor) reads this instead of a fixed constant.</summary>
    [JsonIgnore]
    public int LocalSeats => (LocalSeatsRaw ?? (SeatSpawnsRaw?.Count ?? 0));
    /// <summary>Gets the resolved per-observer snapshot disclosure policy — <see cref="Disclosure"/>, or
    /// <see cref="WorldObserverDisclosure.Default"/> when this world authors none.</summary>
    [JsonIgnore]
    public WorldObserverDisclosure ObserverDisclosure => (Disclosure ?? WorldObserverDisclosure.Default);
    /// <summary>Gets the stand-in color sequence — ABSENT resolves to the inert additive sequence.</summary>
    [JsonIgnore]
    public WorldSequence PeerColors => (PeerColorsRaw ?? WorldSequence.AdditiveDefault);
    /// <summary>Gets the independently authored producer-state sequences for peer bodies — ABSENT resolves to the
    /// inert index sequence (no variation).</summary>
    [JsonIgnore]
    public WorldPopulationVariation PeerVariation => (PeerVariationRaw ?? WorldPopulationVariation.Default);
    /// <summary>Gets the per-seat boot-activation policy, one entry per <see cref="LocalSeats"/>: the authored entries
    /// for the leading seats in order, and <see cref="SeatActivationPolicy.OnDemand"/> for every seat past them. ABSENT
    /// resolves to every seat OnDemand, so a world boots with no seat filled until something claims one. Entries past
    /// the last declared seat name no seat: a module that boots its first seat (the standard player module) composes
    /// into a world of any seat count, a seatless one included.</summary>
    [JsonIgnore]
    public IReadOnlyList<SeatActivationPolicy> SeatActivation => ResolveSeatActivation(authored: SeatActivationRaw, localSeats: LocalSeats);
    /// <summary>Gets the authored spawn assignments, repeating the last name for remaining local seats.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> SeatSpawns => ((SeatSpawnsRaw is { Count: > 0 } authored)
        ? ((authored.Count >= LocalSeats) ? authored : [.. authored, .. Enumerable.Repeat(element: authored[^1], count: (LocalSeats - authored.Count))])
        : (SeatSpawnsRaw ?? []));
    /// <summary>Gets the independently authored producer-state sequences for local-seat bodies — ABSENT resolves to
    /// the inert index sequence (no variation).</summary>
    [JsonIgnore]
    public WorldPopulationVariation SeatVariation => (SeatVariationRaw ?? WorldPopulationVariation.Default);

    private static IReadOnlyList<SeatActivationPolicy> ResolveSeatActivation(IReadOnlyList<SeatActivationPolicy>? authored, int localSeats) {
        if (localSeats <= 0) {
            return [];
        }

        if (authored?.Count == localSeats) {
            return authored;
        }

        var activation = new SeatActivationPolicy[localSeats];

        for (var index = 0; (index < localSeats); index++) {
            activation[index] = (((authored is not null) && (index < authored.Count))
                ? authored[index]
                : SeatActivationPolicy.OnDemand
            );
        }

        return activation;
    }
}
/// <summary>What happens to a parked body (one whose player disconnected inside <c>bodies.reconnectGraceSeconds</c>)
/// when its player comes back, and when the grace runs out with no one back. With no grace authored nothing parks, and
/// neither option has anything to act on. Both defaults are the neutral mechanism: a reconnect is handed back exactly
/// the body it left, with the authority the admission door grants the new connection, and a park ends when the grace
/// the author set ends. Every other choice is the author's to turn on.</summary>
/// <param name="Resume">What a matching reconnect takes back (<see cref="WorldReconnectResume"/>).</param>
/// <param name="Expiry">What a park whose grace ran out does (<see cref="WorldReconnectExpiry"/>).</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldReconnect(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] WorldReconnectResume Resume = WorldReconnectResume.Body,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] WorldReconnectExpiry Expiry = WorldReconnectExpiry.Remove
) {
    /// <summary>The neutral policy: a reconnect resumes the parked body, and a lapsed park removes it.</summary>
    public static WorldReconnect Neutral { get; } = new();
}
/// <summary>What a reconnect that matches a parked body takes back. A local seat matches by its profile, a network
/// player by its verified admission identity, and a traveller handed over by another authority by its credential.
/// Authority follows the connection in every case: the parked generation's grants are released when it disconnects,
/// and a grant revoked from it while it was connected stays revoked when it resumes.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldReconnectResume>))]
public enum WorldReconnectResume : byte {
    /// <summary>The parked body as it stands, its pose and state kept, with the grants the admission door decides for
    /// the new connection. The default: the engine neither discards the body the author asked it to keep nor carries a
    /// grant past the connection that held it.</summary>
    Body = 0,

    /// <summary>The parked body as <see cref="Body"/> does, and every grant its generation held when it disconnected,
    /// runtime acquisitions included, each granted again through the grant door (one a rival took meanwhile is
    /// refused by name). A local seat's grants survive its park whatever this says.</summary>
    Grants = 1,

    /// <summary>A fresh body: the parked one is removed, and the reconnect is admitted as a new arrival (a local seat at
    /// its spawn, a network player in the body <c>bodies.arrivals.bodies</c> gives it and wherever <c>bodies.arrivals</c>
    /// places it). A traveller handed over by another authority that resumes by its credential has no arrival here,
    /// since the credential names the parked body, so it resumes as <see cref="Body"/> does.</summary>
    Fresh = 2,
}
/// <summary>What a park does when its grace runs out with no reconnect.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldReconnectExpiry>))]
public enum WorldReconnectExpiry : byte {
    /// <summary>The body is removed: its slot frees and, for a network player, its admission ends. The default: the
    /// body lives exactly as long as the grace the author set.</summary>
    Remove = 0,

    /// <summary>The body stays where it stands, parked with no deadline, until its player reconnects. It keeps its slot
    /// and, for a network player, its place against <c>bodies.networkPlayers</c>; the <c>$parked:</c> channel reads it
    /// as parked forever.</summary>
    Stand = 1,

    /// <summary>The body is moved to an arrival, then stands there as <see cref="Stand"/> does: a network player to the
    /// point <c>bodies.arrivals</c> chooses for it, a local seat to its own spawn. When the arrivals policy refuses (it
    /// admits no visitors, or no point qualifies and its fallback refuses), the body is removed.</summary>
    Arrival = 2,
}
/// <summary>One participant-specific input-hold override. An omitted body uses the section defaults. The compiled
/// shape — <see cref="Ticks"/> is simulation ticks, the unit the runtime actually consumes. The document and the
/// <c>world.row.set inputHold</c> console verb both author this in seconds instead
/// (<see cref="WorldInputHoldParticipantAuthoring"/>); <see cref="WorldInputHoldAuthoring.Compile"/> is the one seam
/// that converts between the two, so this type itself never sees a raw tick literal from a document.</summary>
/// <param name="BodyIndex">The participant's 0-based population body index.</param>
/// <param name="Ticks">The authored hold floor, in simulation ticks.</param>
/// <param name="Equalized">Whether this participant contributes to and receives the shared maximum.</param>
public readonly record struct WorldInputHoldParticipant(int BodyIndex, int Ticks, bool Equalized);
/// <summary>The world's participant input-hold policy. Measured holds raise authored floors, the applied value is
/// capped by <see cref="CeilingTicks"/>, and a lower target must remain unchanged for <see cref="LowerAfterTicks"/>
/// before the applied hold descends one tick per simulation tick. The compiled shape — every <c>*Ticks</c> field is
/// simulation ticks, the unit <c>Server.WorldInputHoldRuntime</c> actually consumes — never what
/// <see cref="WorldDefinition.InputHold"/> itself stores (that field is the authored seconds shape,
/// <see cref="WorldInputHoldAuthoring"/>; see its own remarks). <see cref="WorldInputHoldAuthoring.Compile"/> and
/// <see cref="ToAuthoring"/> are the two conversions, both parameterized on a simulation rate rather than a pinned
/// constant, since a world's rate is authored (<see cref="WorldSimulationDefaults"/>). The separate addon-mutation ABI
/// (<c>Puck.World.Server.WorldAddonMutationDecoder</c>) still constructs this type directly with raw ticks — a live
/// runtime API, not authored document content, and out of either conversion's reach by architecture.</summary>
/// <param name="CeilingTicks">The maximum applied hold, in simulation ticks.</param>
/// <param name="LowerAfterTicks">How many simulation ticks a lower target must remain unchanged before descent.</param>
/// <param name="DefaultTicks">The authored hold floor for participants without an override.</param>
/// <param name="EqualizeByDefault">Whether participants without an override share the maximum.</param>
/// <param name="Participants">Participant-specific floor and distribution overrides, keyed by body index.</param>
public readonly record struct WorldInputHoldSettings(
    int CeilingTicks,
    int LowerAfterTicks,
    int DefaultTicks,
    bool EqualizeByDefault,
    IReadOnlyList<WorldInputHoldParticipant> Participants
) {
    /// <summary>The fewest expired history entries a held participant drops at once: its history compacts only when at
    /// least this many, and at least half of it, have expired.</summary>
    public const int HistoryCompactionFloor = 256;

    /// <summary>The longest ceiling, in simulation ticks, whose participant history (<see cref="HistoryBound"/>) an
    /// <see cref="int"/>-counted list can hold. How long a hold may be is the author's choice; this is only the
    /// representable limit, refused where the hold is authored.</summary>
    public const int MaxCeilingTicks = (((int.MaxValue - HistoryCompactionFloor) / 2) - 1);

    /// <summary>Returns the most entries a participant's history holds under a ceiling: after every step either fewer
    /// than <see cref="HistoryCompactionFloor"/> entries have expired ahead of the live window, or fewer than half the
    /// history has, and the live window is at most one more than the ceiling.</summary>
    /// <param name="ceilingTicks">The ceiling, at most <see cref="MaxCeilingTicks"/>.</param>
    /// <returns>The entry count.</returns>
    public static int HistoryBound(int ceilingTicks) => ((2 * (ceilingTicks + 1)) + HistoryCompactionFloor);

    /// <summary>Decompiles this compiled (ticks) settings row back to its authored (seconds) shape, at
    /// <paramref name="ratePerSecond"/> — the inverse of <see cref="WorldInputHoldAuthoring.Compile"/>. Exact whenever
    /// every tick count is a multiple of <paramref name="ratePerSecond"/> (every value a live seconds-authored
    /// <c>world.row.set inputHold</c> compiled through <see cref="WorldInputHoldAuthoring.Compile"/> is); a raw tick
    /// count from the addon-mutation ABI that is not may round-trip to the nearest second, one tick off on
    /// reconversion — see <see cref="WorldSimulationTickConversion.SecondsFromTicks"/>'s remarks.</summary>
    /// <param name="ratePerSecond">The simulation rate (Hz) this settings row runs under — a world's own
    /// <see cref="WorldDefinition.SimulationRateHz"/>.</param>
    public WorldInputHoldAuthoring ToAuthoring(uint ratePerSecond) {
        var participants = new WorldInputHoldParticipantAuthoring[Participants.Count];

        for (var index = 0; (index < participants.Length); index++) {
            var participant = Participants[index];

            participants[index] = new WorldInputHoldParticipantAuthoring(
                BodyIndex: participant.BodyIndex,
                Seconds: WorldSimulationTickConversion.SecondsFromTicks(
                    ticks: participant.Ticks,
                    ratePerSecond: ratePerSecond
                ),
                Equalized: participant.Equalized
            );
        }

        return new WorldInputHoldAuthoring(
            CeilingSeconds: WorldSimulationTickConversion.SecondsFromTicks(
                ticks: CeilingTicks,
                ratePerSecond: ratePerSecond
            ),
            LowerAfterSeconds: WorldSimulationTickConversion.SecondsFromTicks(
                ticks: LowerAfterTicks,
                ratePerSecond: ratePerSecond
            ),
            DefaultSeconds: WorldSimulationTickConversion.SecondsFromTicks(
                ticks: DefaultTicks,
                ratePerSecond: ratePerSecond
            ),
            EqualizeByDefault: EqualizeByDefault,
            Participants: participants
        );
    }
}
