using Puck.Commands;
using Puck.Hosting;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// Predicts each remote seat's own body with the authority's own body step: the seat's authority delivers the exact
/// continuation of the body after each delivered tick (<see cref="WorldOwnBody"/>, disclosed to the seat alone); the
/// prediction restores it into a private population built from the document that authority delivered, then steps it
/// through the batches the seat sent that the authority had not yet taken, to the authority tick an input sent now
/// lands at. The stepped body is kept between predictions as a path, and each prediction steps only the ticks new since
/// the last: a delivery that agrees with the path at its tick leaves it standing, and one that disagrees replaces it.
/// </summary>
/// <remarks>
/// <para>The invariant: a prediction restores the body at the index, and with the entry, its authority holds it under
/// (<see cref="WorldPopulation.RestorePredicted"/>), and steps it with the authority's own tick of bodies
/// (<see cref="WorldPopulation.StepBodies"/>) on the one input fold (<see cref="WorldAcceptedInput.Fold"/>, taken
/// through the body's one owner-input write, its presses at the times the authority's door admits them,
/// <see cref="WorldInputOwner.PredictRemote"/>) every authority runs, so equal continuations and equal inputs give equal
/// bodies, and a correction is a real divergence, never rounding. What enforces it: the client project cannot name the
/// step, this type, in the composition root, holds no motion code of its own, and the authority's tick reaches its
/// bodies only through that one sequence.</para>
/// <para>The path's invariant: the body a seat's path holds at its tip is the body a replay from the latest
/// continuation would reach, restored and stepped through the same batches on the same ticks. The path is kept only
/// while the latest continuation agrees with it at its tick, part by part
/// (<see cref="WorldPopulation.PredictedBodyParts(int, ReadOnlySpan{int}, Span{ulong})"/>: every continuation section of the
/// body and its entry, its contact observation, profile and registers, the attached solid rows and the bodies carrying
/// them) and in its engine tick, and
/// while every batch the path took on every tick from there to its tip is the one a replay takes now (one schedule
/// rule, which the step and the check both read). What enforces it: one private door decides on every prediction
/// whether the path stands, and the population is this type's own, written only by a restore and the step. A state
/// correction is counted against each part that differed. What the population holds outside the predicted slot and
/// the attached rows is not compared; a restore releases every other slot.</para>
/// <para>Where it stops: the step also reads what lies outside the body. The static ground, gravity, orbits, kits and
/// motion programs come from the client's copy of the document, the attached solids' poses from the continuation and
/// then from the same attached refresh the authority runs; other bodies (and a solid attached to one), field regions,
/// state-bound values the authority changed and rule writes to the body's registers are not predicted, and show as a
/// correction at the next delivery, named by the part that differed. A seat riding another body is not predicted, and neither is
/// one whose predicted steps pass through a portal's glass (<see cref="WorldFaceRegion.Sweep"/>): the crossing is the
/// authority's, so the seat steers from what was delivered until the crossing is delivered.</para>
/// <para>Timing is measured, never mapped: each sent batch carries the seat clock tick it was sent at, and the lead is
/// the least of the recent answers' authority ticks less their batches' sent seat ticks, which carries the two clocks'
/// offset and the link's delay in one figure. A batch is taken at its sent seat tick plus the lead, and an input sent now
/// lands at the seat clock plus the lead, but never at or before a tick the authority has delivered. A prediction
/// reaches as far as the sent history holds the batch its continuation holds: a correction costs one replay across the
/// round trip, and no step count switches prediction off.</para>
/// <para>What a presentation shows of a correction: a replaced path that holds another pose for the tick the seat last
/// presented is handed over as a <see cref="WorldPredictionCorrection"/>, which the client eases out over the lead with
/// its render-error easer, or snaps past the world's smoothing bound; both are counted, with the distances by which the
/// authority's continuation missed the presented body.</para>
/// <para>Nothing a prediction does reaches an authority or the delivered mirror: its population and arena are its own.
/// Every member runs on the host pump; a seat's private population alone is built on the thread pool and adopted on the
/// pump.</para>
/// </remarks>
/// <param name="client">The presentation client whose seats are predicted.</param>
/// <param name="packageDocument">Returns the client's own whole copy of the document a documentId names, from the package it
/// shipped with, or <see langword="null"/> when it holds none; a prediction then builds from the document delivered.</param>
public sealed class WorldSeatPrediction(WorldClient client, Func<string?, WorldDefinition?> packageDocument) : IWorldSeatPrediction {
    /// <summary>The authority ticks a seat's predicted path keeps, oldest dropped first: a continuation further behind the
    /// path's tip than this is replayed from rather than checked against the path.</summary>
    public const int PathTicks = 512;

    // The serial of no batch: a path or continuation that has taken none of the held batches.
    private const long NoBatch = long.MinValue;

    // One tick of a seat's predicted path, after its step: the engine tick it completed at, the last batch taken by its
    // serial (WorldSeatSentInput.FirstSerial), the lead its batches were scheduled under and the body's pose, with the
    // position it is drawn at (WorldBody.PresentedFixedPosition), which the seat presents. Its parts
    // (WorldPopulation.PredictedBodyParts) are kept beside it, in the seat's PathParts at the same place.
    private readonly record struct PathTick(ulong Tick, ulong EngineTick, long Applied, long Lead, FixedVector3 Position, FixedQuaternion Orientation, FixedVector3 Shown);

    // Why a path's batches disagree with a replay's, counted against every correction whose batches differ.
    private enum InputCause : byte {
        // The authority's answer names another batch held at the continuation's tick than the path held there.
        AnsweredBatch,
        // The path took its batches on some tick under another lead than the one a replay takes them under now.
        Lead,
        // Under the same lead, a batch's sent tick puts it on another tick than the path took it (a re-anchored clock).
        Schedule,
    }

    // Why a path does not stand for the latest continuation.
    private enum PathCause : byte {
        Agrees,
        // No path covers the continuation's tick: none yet, another document or population, or a tick outside it.
        Restart,
        // The continuation's body or engine tick is not the path's at that tick.
        State,
        // A batch the path took, on some tick from the continuation to the tip, is not the one a replay takes.
        Input,
    }

    private sealed class Seat {
        public WorldDefinition? Definition;
        public WorldPopulation? Population;
        // The population being built off the pump, and the document it is built from.
        public (WorldDefinition For, BackgroundBuild<WorldPopulation> Build)? Building;
        public ReadOnlyMemory<byte> EntryBytes;
        public WorldPopulationEntryCheckpoint Entry;
        public WorldAttachedSolidCheckpoint[] Attached = [];
        public WorldPopulationEntryCheckpoint[] Carriers = [];
        public bool Decoded;
        // The decoded continuation's parts, taken when first compared.
        public readonly ulong[] EntryParts = new ulong[WorldPopulation.PredictedBodyPartCount];
        public bool EntryPartsTaken;
        // What the seat is bound to (Bind): its authority, the delivery span of that authority's mirror and the body's
        // address there, index and generation.
        public WorldAuthorityEndpoint? Endpoint;
        public Puck.Abstractions.Presentation.DeliverySpan? Span;
        public WorldEntityAddress Entity;
        // The tip of each prediction by the authority tick it reached, and the distance by which the authority last missed one.
        public readonly (ulong Tick, FixedVector3 Position)[] Trail = new (ulong Tick, FixedVector3 Position)[64];
        public ulong ConfirmedAt = ulong.MaxValue;
        public FixedQ4816? Error;
        // The authority tick a batch lands at less the seat clock tick it was sent at, each answered batch's answer tick
        // less its sent clock tick (WorldSeatSentInput.Sent.ClientTick): the least of the recent ones, since a batch held
        // up in a burst lands later than the link's own delay, and predicting that far ahead would carry the body past
        // where the authority takes the next input. The lead carries the clocks' offset and the link's delay in one
        // measured figure, so no mapping of one clock onto the other enters a prediction: a mapping anchored before
        // the authority dropped steps would time a send past the tick that answers it.
        public readonly SlidingAggregate<MinMonoid<long>, long, long> Leads = new(capacity: 16);
        public uint LeadSequence;
        public ulong LeadEpoch;
        // The owner incarnation (WorldSeatSentInput.Incarnation) the leads were timed under, or null when none since the
        // seat was bound.
        public long? Incarnation;
        public double PredictedAt = double.NaN;
        public bool Predicted;
        public string Reason = "no prediction asked";
        public string? PopulationRefusal;
        public WorldPredictedBody Body;
        // The path: the population's slot PathBodyIndex holds PathBody, restored from the continuation at BaseTick in
        // PathSource and stepped through TipTick, and Path and PathParts hold every tick of it from BaseTick (the latest
        // PathTicks of them).
        public readonly PathTick[] Path = new PathTick[PathTicks];
        public ulong[][]? PathParts;
        public bool PathLive;
        public WorldDefinition? PathSource;
        public WorldBody? PathBody;
        public int PathBodyIndex;
        // The slots of the bodies carrying attached solids, restored beside PathBody, and the owner the body's input is
        // admitted under.
        public int[] PathCarriers = [];
        public Principal PathOwner;
        // Each field region's travel resistance, which a prediction cannot read from its authority: zero.
        public FixedQ4816[] Resistance = [];
        public ulong BaseTick;
        public ulong TipTick;
        // The tick whose step carried the body through a door's glass, which is the path's tip, and what it reached.
        public ulong? CrossedAt;
        public string? CrossedReason;
        // The latest correction the seat's presentation was handed, and how many it has been.
        public WorldPredictionCorrection Correction;
        public long CorrectionSerial;
    }

    private readonly Seat[] m_seats = [.. Enumerable.Range(start: 0, count: PlayerRoster.MaxSlots).Select(selector: static _ => new Seat())];
    // The state corrections each part took part in (WorldPopulation.PredictedBodyPartName), then those whose engine tick
    // differed; and the parts a replay check holds the path's tip in while it replays.
    private readonly long[] m_partCorrections = new long[WorldPopulation.PredictedBodyPartCount + 1];
    // The restores whose restored body digested otherwise than its continuation, by each part that differed.
    private readonly long[] m_inexactParts = new long[WorldPopulation.PredictedBodyPartCount];
    // The carriers of those restores whose restored entry digested otherwise, by each entry part that differed, then
    // those not restored at all.
    private readonly long[] m_inexactCarrierParts = new long[WorldPopulation.PredictedEntryPartCount + 1];
    private readonly long[] m_inputCauses = new long[Enum.GetValues<InputCause>().Length];
    // The corrections a presentation of the predictions showed, by the distance each moved the presented body; and the
    // distances by which the authority's continuation missed what the seat had presented for its tick.
    private DistanceTally m_presented;
    private DistanceTally m_missed;

    /// <summary>Gets the presented corrections since boot wider than the world's smoothing bound
    /// (<see cref="WorldMotionDefaults.MaxSmoothError"/>), which a presentation snaps rather than eases.</summary>
    public long PresentedSnaps { get; private set; }
    /// <summary>Gets the corrections since boot that moved what a seat presents: a replaced path that held another pose
    /// for the tick the seat last presented, or a lead that presents an earlier tick.</summary>
    public long PresentedCorrections => m_presented.Count;
    private readonly ulong[] m_checkParts = new ulong[WorldPopulation.PredictedBodyPartCount];

    /// <summary>Gets the predictions made since boot.</summary>
    public long Predictions { get; private set; }
    /// <summary>Gets the authority ticks stepped since boot: each tick a path advanced past its tip, and each tick a restore
    /// replayed.</summary>
    public long StepsTaken { get; private set; }
    /// <summary>Gets the private populations built since boot, one for each delivered document a seat predicted in.</summary>
    public long PopulationsBuilt { get; private set; }
    /// <summary>Gets the paths restored from a continuation since boot: a seat's first, each correction, and each path
    /// that no longer covered the continuation's tick.</summary>
    public long Restores { get; private set; }
    /// <summary>Gets the restores since boot whose continuation disagreed with the path's own body at its tick; each is
    /// also counted against every part that differed (<see cref="StateCorrectionsOf"/>).</summary>
    public long StateCorrections { get; private set; }
    /// <summary>Gets the restores since boot whose body agreed with the continuation but whose path took, on some tick from
    /// the continuation to its tip, another batch than a replay takes. Every correction whose batches differ, a state
    /// correction among them, is also counted by its cause (<see cref="InputCorrectionsOf"/>).</summary>
    public long InputCorrections { get; private set; }
    /// <summary>Gets the restores since boot whose restored body digested otherwise than the continuation it was restored
    /// from: a restore that is not exact makes every later delivery a correction.</summary>
    public long InexactRestores { get; private set; }
    /// <summary>Gets the predictions since boot that <see cref="CheckReplays"/> replayed from their continuation.</summary>
    public long ReplayChecks { get; private set; }
    /// <summary>Gets the checked predictions since boot whose path disagreed with the replay from their continuation, in
    /// the body at the tip or in the crossing that stopped it.</summary>
    public long ReplayMismatches { get; private set; }
    /// <summary>Gets or sets a value indicating whether each prediction that continues a seat's path also replays from its
    /// continuation and compares the two tips (<see cref="ReplayChecks"/>, <see cref="ReplayMismatches"/>): the check that
    /// the path is the replay. A checked prediction costs a whole replay.</summary>
    public bool CheckReplays { get; set; }

    /// <summary>Returns the state corrections since boot in which one part of the body's continuation differed.</summary>
    /// <param name="part">The 0-based part (<see cref="WorldPopulation.PredictedBodyPartName"/>), or
    /// <see cref="WorldPopulation.PredictedBodyPartCount"/> for the engine tick.</param>
    /// <returns>The corrections.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="part"/> names no part.</exception>
    public long StateCorrectionsOf(int part) => m_partCorrections[part];
    /// <summary>Returns the corrections since boot whose batches differed from a replay's for one cause, whether or not
    /// the body also differed: 0, the authority's answer named another batch held at the continuation's tick; 1, the
    /// path scheduled a tick under another lead; 2, under the same lead a batch fell on another tick.</summary>
    /// <param name="cause">The 0-based cause.</param>
    /// <returns>The corrections.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="cause"/> names no cause.</exception>
    public long InputCorrectionsOf(int cause) => m_inputCauses[cause];

    /// <inheritdoc/>
    /// <remarks>Invariant: everything a seat holds of its prediction (the cached answer, the path, the trail of tips, the
    /// correction, the leads, the sent batches and the clock its input is timed by) was taken in one delivery span of one authority's
    /// mirror, of one incarnation of the body. This is the one door every prediction passes: it binds the seat to the
    /// span and body it reads before anything is read or answered (<see cref="Bind"/>), forgets all of it when either
    /// moved, and refuses an answer whose span moved while it was computed.</remarks>
    public bool TryPredict(int slot, out WorldPredictedBody body) {
        var seat = m_seats[slot];
        var clock = client.SeatClockSeconds;
        var routed = client.TrySeatInputOwner(owner: out var owner, route: out var route, slot: slot);
        var span = Bind(route: (routed ? route : null), seat: seat, slot: slot);

        if (seat.PredictedAt != clock) {
            var shown = (seat.Predicted ? seat.Body : (WorldPredictedBody?)null);

            seat.PredictedAt = clock;
            seat.Reason = ((routed ? Predict(body: out seat.Body, owner: owner, route: route!, seat: seat, shown: shown, slot: slot) : "the seat's input is not admitted at its authority") ?? string.Empty);
            // The continuation, the answer and the poses read were the span's the seat is bound to only while it stands.
            if ((seat.Reason.Length == 0) && !ReferenceEquals(objA: span, objB: route!.Endpoint.Mirror.DeliverySpan)) {
                seat.Reason = "the seat's delivery span moved while it was predicted";
            }
            seat.Predicted = (seat.Reason.Length == 0);
        }

        body = seat.Body;
        return seat.Predicted;
    }
    // Binds a seat to the delivery span of its authority's mirror and the incarnation of the body it predicts, and
    // forgets everything it held when either moved: a restore, a cut or a crossing can replace the span while the
    // endpoint, the body's index and the seat clock stand, and every tick, pose and answer of the replaced span is
    // another timeline's. Answers the span bound, or null for a seat with no remote body to predict.
    private Puck.Abstractions.Presentation.DeliverySpan? Bind(Seat seat, int slot, WorldAuthorityRoute? route) {
        var remote = ((route is not null) && !route.Endpoint.ClockOwnedHere && (route.EntityIndex >= 0));
        var endpoint = (remote ? route!.Endpoint : null);
        var span = (remote ? endpoint!.Mirror.DeliverySpan : null);
        var entity = (remote ? route!.Entity : default);

        if (ReferenceEquals(objA: seat.Endpoint, objB: endpoint) && ReferenceEquals(objA: seat.Span, objB: span) && (seat.Entity == entity)) {
            return span;
        }
        var timed = (seat.Span is not null);

        seat.Endpoint = endpoint;
        seat.Span = span;
        seat.Entity = entity;
        seat.PredictedAt = double.NaN;
        seat.Predicted = false;
        seat.Body = default;
        seat.Reason = "no prediction asked";
        seat.PathLive = false;
        seat.CrossedAt = null;
        seat.CrossedReason = null;
        Array.Clear(array: seat.Trail);
        seat.ConfirmedAt = ulong.MaxValue;
        seat.Error = null;
        seat.Correction = default;
        // The leads are timed again from the answers the new span gives, the one standing as it opens taken as seen.
        seat.Leads.Clear();
        seat.Incarnation = null;
        // The sent batches were stamped, and the seat's clock anchored, on the replaced span's ticks; the next send anchors
        // it on the new span's, and only batches sent from here are timed against the new span's answers. This holds
        // whatever the seat binds to now: a replaced span withdraws the seat's input publication with everything else,
        // so the seat is first bound to no route, and the new span reaches it only after that.
        if (timed) {
            client.SeatSentInput(slot: slot).Restart();
        }
        return span;
    }

    /// <inheritdoc/>
    public string Describe(int slot) {
        var seat = m_seats[slot];
        var counts = string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{Predictions} prediction(s), {StepsTaken} step(s), {Restores} restore(s), {(StateCorrections + InputCorrections)} correction(s) ({StateCorrections} of state{DescribeParts(counts: m_partCorrections, named: WorldPopulation.PredictedBodyPartCount)},{InputCorrections} of input; batches differed: answered batch {m_inputCauses[(int)InputCause.AnsweredBatch]}, lead {m_inputCauses[(int)InputCause.Lead]}, schedule {m_inputCauses[(int)InputCause.Schedule]}), {InexactRestores} inexact restore(s){DescribeParts(counts: m_inexactParts, named: WorldPopulation.PredictedBodyPartCount)}{DescribeParts(counts: m_inexactCarrierParts, last: "not restored", named: WorldPopulation.PredictedEntryPartCount, prefix: "; carriers' ")}, {PopulationsBuilt} population(s); presented {m_presented.Count} correction(s), {PresentedSnaps} snapped, {m_presented.Describe()}; the authority missed the presented body {m_missed.Count} time(s), {m_missed.Describe()}");

        if (CheckReplays || (ReplayChecks != 0L)) {
            counts = string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{counts}; {ReplayChecks} replay check(s), {ReplayMismatches} mismatch(es){(CheckReplays ? string.Empty : ", checks off")}");
        }
        if (!seat.Predicted) {
            return $"off({seat.Reason}); {counts}";
        }
        var missed = ((seat.Error is { } error)
            ? string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"last missed by {(double)error:0.###} m")
            : "no prediction answered yet");

        return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"predicted {seat.Body.Steps} tick(s) past tick {seat.Body.ContinuationTick}, {missed}; an input sent lands {((seat.Leads.Count == 0) ? 0L : seat.Leads.Aggregate)} tick(s) past the seat's clock (the least of the last {seat.Leads.Count} answered batches' answer tick less sent seat-clock tick), the authority's clock drifted {client.SeatSentInput(slot: slot).Clock.Moved} tick(s) against the seat's since it settled, after the seat's clock stood still across {client.SeatSentInput(slot: slot).Clock.Shifted} tick(s); {counts}");
    }
    // Names the parts counted, with how many each: empty while none has. A count past the named parts is named last.
    private static string DescribeParts(long[] counts, int named, string last = "engine tick", string prefix = ": ") {
        var text = new System.Text.StringBuilder();

        for (var part = 0; (part < counts.Length); part++) {
            if (counts[part] == 0L) {
                continue;
            }
            var name = ((part < Math.Min(val1: counts.Length, val2: named)) ? WorldPopulation.PredictedBodyPartName(part: part) : last);

            _ = text.Append(value: ((text.Length == 0) ? prefix : ", ")).Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{name} {counts[part]}");
        }

        return text.ToString();
    }
    // The count, mean and largest of a run of distances.
    private struct DistanceTally {
        private double m_sum;
        private FixedQ4816 m_largest;

        public long Count { get; private set; }

        public void Add(FixedQ4816 distance) {
            Count++;
            m_sum += (double)distance;
            m_largest = FixedQ4816.Max(x: m_largest, y: distance);
        }
        public readonly string Describe() => ((Count == 0L)
            ? "none"
            : string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"mean {(m_sum / Count):0.###} m, largest {(double)m_largest:0.###} m"));
    }
    // Predicts one seat's body, answering null, or why it predicted nothing. shown is the prediction the seat presented
    // last, which a replaced path is a correction of.
    private string? Predict(Seat seat, int slot, Principal owner, WorldAuthorityRoute route, WorldPredictedBody? shown, out WorldPredictedBody body) {
        body = default;
        if (route.Endpoint.ClockOwnedHere || (route.EntityIndex < 0)) {
            return "the seat's authority runs in this process";
        }

        var endpoint = route.Endpoint;
        var mirror = endpoint.Mirror;
        var definition = endpoint.Definition;

        if (ReferenceEquals(objA: definition, objB: WorldProjection.Undisclosed)) {
            return "no document is delivered";
        }
        if (!mirror.TryOwnBody(body: out var own, owner: owner)) {
            return $"no continuation is delivered for {owner.Describe()}";
        }
        if ((own.Body != route.EntityIndex) || (own.Generation != route.Entity.Generation)) {
            return "the delivered continuation is another body's";
        }
        if (mirror.Mount(index: route.EntityIndex) >= 0) {
            return "the body rides another";
        }

        var sent = client.SeatSentInput(slot: slot);

        // Every authority, and every span of one, numbers its own ticks: the seat was bound to this one (Bind), so it
        // times its input against it afresh.
        if (!ReferenceEquals(objA: sent.Endpoint, objB: endpoint) || !sent.Clock.IsAnchored) {
            return "no input is sent to the seat's authority yet";
        }

        var answered = mirror.TryInputAnswer(answer: out var answer, owner: owner);

        // Every owner incarnation numbers its input epochs and sequences afresh (a crossing rebuilds the seat's input,
        // even at the same authority), so its batches are timed only against answers given after it began: the leads
        // of the incarnation before are forgotten, and the answer standing when it began, which answers that one's
        // input, is taken as already seen.
        if (seat.Incarnation != sent.Incarnation) {
            seat.Incarnation = sent.Incarnation;
            seat.Leads.Clear();
            (seat.LeadSequence, seat.LeadEpoch) = (answered ? (answer.Sequence, answer.Epoch) : (0U, 0UL));
            seat.PathLive = false;
        }
        var answeredBatch = -1;

        if (answered && sent.TryFindSent(answeredAt: answer.Tick, epoch: answer.Epoch, sequence: answer.Sequence, position: out var answeredPosition)) {
            answeredBatch = answeredPosition;
        }
        if ((answeredBatch >= 0) && ((answer.Sequence != seat.LeadSequence) || (answer.Epoch != seat.LeadEpoch))) {
            seat.Leads.Push(value: ((long)answer.Tick - (long)sent.At(position: answeredBatch).ClientTick));
            seat.LeadSequence = answer.Sequence;
            seat.LeadEpoch = answer.Epoch;
        }
        if (seat.Leads.Count == 0) {
            return "no answered input is timed yet";
        }

        var now = client.SeatClockTicks(rateHz: definition.SimulationRateHz);
        var delivered = Math.Max(val1: mirror.Tick, val2: own.Tick);
        // An input sent now lands after the latest tick the authority has delivered, whatever the recent answers timed:
        // an authority that ran ahead of the seat's clock (the seat dropped steps) raises the lead at once.
        var lead = Math.Max(val1: seat.Leads.Aggregate, val2: (((long)delivered + 1L) - (long)now));

        sent.Clock.Observe(clientTick: now, deliveredTick: delivered);

        var steps = (((long)now + lead) - (long)own.Tick);
        var target = (own.Tick + ((ulong)steps));
        // The step's code (kits, motion programs, field programs) is content the client ships: the client's own copy of a document
        // the authority runs is whole, where the delivered one is what the authority disclosed.
        var source = (packageDocument(arg: definition.DocumentId) ?? definition);

        if (TryPopulation(definition: source, seat: seat) is { } refusal) {
            return refusal;
        }

        if (!TryDecode(own: in own, seat: seat)) {
            return "the continuation does not decode";
        }

        // The authority's answer to an earlier prediction: what was predicted for the continuation's tick against where the
        // body stood after it. A prediction is relied on only while the authority keeps confirming it.
        var reached = seat.Trail[(int)(own.Tick % ((ulong)seat.Trail.Length))];

        if ((reached.Tick == own.Tick) && (own.Tick != seat.ConfirmedAt)) {
            seat.ConfirmedAt = own.Tick;
            seat.Error = (reached.Position - seat.Entry.Body.Pose.Position).Length;
            m_missed.Add(distance: seat.Error.Value);
        }

        // The last batch the body has taken, by its position in the sent history: the authority takes a held batch again
        // on every tick no newer one arrives, its relative movement spent, so the prediction does too. The authority's
        // answer names the batch it last took and the tick it took it in, so a continuation at or after that tick holds
        // that batch and none sent after it that carries events: a batch a stalled link still holds is replayed from the
        // continuation (on the first step, where its sent tick and the lead are already past, as the burst that delivers
        // it is taken at once) rather than counted as taken because the least lead has passed. The answer names only a
        // batch that carries events, so the batches after it that carry none are taken as the lead schedules them, up to
        // the first that carries events, which the answer would have named had it been taken. Without an answer for the
        // continuation's tick, the lead decides.
        var applied = -1;

        if ((answeredBatch >= 0) && (answer.Tick <= own.Tick)) {
            applied = answeredBatch;
            for (var held = (answeredBatch + 1); (held < sent.Count); held++) {
                ref readonly var next = ref sent.At(position: held);

                if ((next.Sequence != 0U) || (((long)next.ClientTick + lead) > ((long)own.Tick))) {
                    break;
                }
                applied = held;
            }
        } else {
            for (var held = 0; (held < sent.Count); held++) {
                if (((long)sent.At(position: held).ClientTick + lead) > ((long)own.Tick)) {
                    break;
                }
                applied = held;
            }
        }

        var start = ((applied >= 0) ? (sent.FirstSerial + applied) : NoBatch);
        var startAnswered = ((answeredBatch >= 0) && (answer.Tick <= own.Tick));

        seat.PathOwner = owner;

        // Batches recorded since the continuation's held one may have pushed it out of the history: past that, which batch
        // the body holds is unknown, and the prediction stops rather than guess.
        if (!Holds(applied: start, sent: sent)) {
            return $"the batch the continuation at tick {own.Tick} holds has left the seat's last {WorldSeatSentInput.Capacity} sent batches";
        }

        var population = seat.Population!;
        // The doors the authority's own portal scan tests, from the one derivation both read (built once per document).
        var doors = WorldFaceCatalog.For(definition: source).PortalDoors(definition: source);
        var stepTicks = FixedTickConversion.PerRate(ratePerSecond: ((uint)definition.SimulationRateHz));
        var cause = Disagreement(lead: lead, own: in own, population: population, seat: seat, sent: sent, source: source, start: start, startAnswered: startAnswered);

        if (cause == PathCause.State) {
            StateCorrections++;
        } else if (cause == PathCause.Input) {
            InputCorrections++;
        }
        if ((cause != PathCause.Agrees) && (Restore(counted: true, lead: lead, own: in own, population: population, seat: seat, source: source, start: start) is { } restoreRefusal)) {
            return restoreRefusal;
        }

        var crossing = Extend(counted: true, doors: doors, lead: lead, own: in own, population: population, seat: seat, sent: sent, source: source, stepTicks: stepTicks, target: target);

        if (CheckReplays && (cause == PathCause.Agrees)) {
            crossing = CheckReplay(crossing: crossing, doors: doors, lead: lead, own: in own, population: population, seat: seat, sent: sent, source: source, start: start, stepTicks: stepTicks, target: target);
        }
        if (crossing is not null) {
            return crossing;
        }

        var tip = seat.Path[PathIndex(tick: target)];
        var previous = ((steps > 0L) ? seat.Path[PathIndex(tick: (target - 1UL))] : tip);
        var rate = FixedQ4816.FromInteger(value: definition.SimulationRateHz);
        var velocity = ((steps > 0L) ? ((tip.Position - previous.Position) * rate) : default);

        if (steps > 0L) {
            seat.Trail[(int)(target % ((ulong)seat.Trail.Length))] = (target, tip.Position);
        }
        // A replaced path moves what the seat presents only where the new path holds another pose for the tick the seat
        // last presented: a correction of a part the body's pose does not show (a carrier's clock, a register) is none.
        // A lead that shrank presents an earlier tick than the seat last did, which it eases as a correction too.
        if (((cause != PathCause.Agrees) || (target < (shown?.Tick ?? 0UL))) && (shown is { } old) && ReferenceEquals(objA: old.Endpoint, objB: endpoint) && (old.Index == route.EntityIndex)) {
            NotePresentedCorrection(lead: lead, maxSmoothError: definition.Motion.MaxSmoothError, now: seat.Path[PathIndex(tick: Math.Clamp(value: old.Tick, min: seat.BaseTick, max: target))], old: in old, rateHz: definition.SimulationRateHz, seat: seat);
        }

        Predictions++;
        body = new WorldPredictedBody(
            ContinuationTick: own.Tick,
            Correction: seat.Correction,
            Endpoint: endpoint,
            Error: seat.Error,
            Index: route.EntityIndex,
            Orientation: tip.Orientation,
            Position: tip.Shown,
            PreviousOrientation: previous.Orientation,
            PreviousPosition: previous.Shown,
            Tick: target,
            Velocity: velocity
        );
        return null;
    }
    // Counts a correction the seat's presentation shows, and arms it for the presentation to ease out (or snap, over the
    // world's smoothing bound) over the seat's lead, the time the divergence took to be answered.
    private void NotePresentedCorrection(Seat seat, in WorldPredictedBody old, in PathTick now, long lead, float maxSmoothError, int rateHz) {
        var moved = (old.Position - now.Shown);

        if ((moved == default) && (old.Orientation == now.Orientation)) {
            return;
        }

        var distance = moved.Length;
        var snaps = ((double)distance > maxSmoothError);

        m_presented.Add(distance: distance);
        if (snaps) {
            PresentedSnaps++;
        }
        seat.Correction = new WorldPredictionCorrection(
            Orientation: (old.Orientation * now.Orientation.Conjugate()),
            Position: moved,
            Seconds: ((float)Math.Max(val1: lead, val2: 1L) / rateHz),
            Serial: ++seat.CorrectionSerial,
            Snaps: snaps
        );
    }
    // Whether a batch serial names a batch the history still holds, or names none while no batch has been dropped: the
    // next batch to take, and the one taken again while none newer arrives, are then both held.
    private static bool Holds(long applied, WorldSeatSentInput sent) => ((applied == NoBatch)
        ? (sent.FirstSerial == sent.ForgottenSerial)
        : (applied >= sent.FirstSerial));
    // The last batch the body has taken after a tick, from the last it had taken before: every next held batch whose sent
    // tick and the lead have reached the tick, in order. The one rule a step takes input by and a path is checked by.
    private static long Schedule(WorldSeatSentInput sent, long applied, long lead, ulong tick) {
        for (var next = ((applied == NoBatch) ? sent.ForgottenSerial : (applied + 1L)); ((next - sent.FirstSerial) < sent.Count); next++) {
            if (((long)sent.At(position: (int)(next - sent.FirstSerial)).ClientTick + lead) > ((long)tick)) {
                break;
            }
            applied = next;
        }

        return applied;
    }
    private static int PathIndex(ulong tick) => ((int)(tick % PathTicks));
    // The parts of the path's body after a tick, in the seat's ring beside the tick itself.
    private static ulong[] PartsAt(Seat seat, ulong tick) {
        var ring = (seat.PathParts ??= new ulong[PathTicks][]);

        return (ring[PathIndex(tick: tick)] ??= new ulong[WorldPopulation.PredictedBodyPartCount]);
    }
    // The decoded continuation's parts, taken once per decoded continuation.
    private static ReadOnlySpan<ulong> EntryParts(Seat seat, WorldPopulation population) {
        if (!seat.EntryPartsTaken) {
            population.PredictedBodyParts(attached: seat.Attached, captured: in seat.Entry, carriers: seat.Carriers, parts: seat.EntryParts);
            seat.EntryPartsTaken = true;
        }

        return seat.EntryParts;
    }
    // Decides whether the seat's path stands for the latest continuation: it covers the continuation's tick, its body
    // there agrees with the continuation part by part at the same engine tick, and on every tick from there to its tip it
    // took the batch a replay from the continuation takes now. The one door every prediction passes before stepping on;
    // a state disagreement is counted against each part that differed.
    private PathCause Disagreement(Seat seat, in WorldOwnBody own, long start, bool startAnswered, long lead, WorldSeatSentInput sent, WorldDefinition source, WorldPopulation population) {
        if (!seat.PathLive || !ReferenceEquals(objA: seat.PathSource, objB: source) || (seat.PathBodyIndex != seat.Entry.Index) ||
            (own.Tick < seat.BaseTick) || (own.Tick > seat.TipTick) || ((seat.TipTick - own.Tick) >= PathTicks) ||
            !Holds(applied: seat.Path[PathIndex(tick: seat.TipTick)].Applied, sent: sent)) {
            return PathCause.Restart;
        }

        var at = seat.Path[PathIndex(tick: own.Tick)];

        if (at.Tick != own.Tick) {
            return PathCause.Restart;
        }

        var expected = EntryParts(seat: seat, population: population);
        var held = PartsAt(seat: seat, tick: own.Tick);
        var stateDiffers = ((at.EngineTick != own.EngineTick) || !expected.SequenceEqual(other: held));
        var inputCause = BatchDisagreement(lead: lead, own: in own, seat: seat, sent: sent, start: start, startAnswered: startAnswered);

        if (inputCause is { } differs) {
            m_inputCauses[(int)differs]++;
        }
        if (stateDiffers) {
            for (var part = 0; (part < expected.Length); part++) {
                if (expected[part] != held[part]) { m_partCorrections[part]++; }
            }
            if (at.EngineTick != own.EngineTick) { m_partCorrections[^1]++; }
            return PathCause.State;
        }

        return ((inputCause is null) ? PathCause.Agrees : PathCause.Input);
    }
    // Whether the batches the path took, from the continuation's tick to its tip, are the ones a replay takes now, and if
    // not, why: the first tick that differs names the cause.
    private static InputCause? BatchDisagreement(Seat seat, in WorldOwnBody own, long start, bool startAnswered, long lead, WorldSeatSentInput sent) {
        var at = seat.Path[PathIndex(tick: own.Tick)];

        if (at.Applied != start) {
            return (startAnswered ? InputCause.AnsweredBatch : ((at.Lead != lead) ? InputCause.Lead : InputCause.Schedule));
        }

        var applied = start;

        for (var tick = (own.Tick + 1UL); (tick <= seat.TipTick); tick++) {
            var path = seat.Path[PathIndex(tick: tick)];

            applied = Schedule(applied: applied, lead: lead, sent: sent, tick: tick);
            if (path.Applied != applied) {
                return ((path.Lead != lead) ? InputCause.Lead : InputCause.Schedule);
            }
        }

        return null;
    }
    // Counts, against each part of a carrying body's entry, the carriers whose restored entry digests otherwise than
    // the continuation's.
    private void CountCarrierParts(Seat seat, WorldPopulation population) {
        Span<ulong> captured = stackalloc ulong[WorldPopulation.PredictedEntryPartCount];
        Span<ulong> restored = stackalloc ulong[WorldPopulation.PredictedEntryPartCount];

        foreach (var carrier in seat.Carriers) {
            population.PredictedEntryParts(captured: in carrier, parts: captured);
            if (!population.PredictedEntryParts(index: carrier.Index, parts: restored)) {
                m_inexactCarrierParts[^1]++;
                continue;
            }
            for (var part = 0; (part < captured.Length); part++) {
                if (captured[part] != restored[part]) { m_inexactCarrierParts[part]++; }
            }
        }
    }
    // Starts the seat's path afresh from the continuation, answering null, or why it does not restore. The path's first
    // tick holds the continuation's own parts, which are the restored body's by construction; a restore whose body
    // digests otherwise is counted.
    private string? Restore(Seat seat, in WorldOwnBody own, long start, long lead, WorldDefinition source, WorldPopulation population, bool counted) {
        WorldBody predicted;

        try {
            predicted = population.RestorePredicted(attached: seat.Attached, captured: in seat.Entry, carriers: seat.Carriers, definition: source);
        } catch (Exception failure) when (failure is InvalidOperationException or ArgumentOutOfRangeException) {
            seat.PathLive = false;
            return $"the continuation does not restore: {failure.Message}";
        }

        var expected = EntryParts(seat: seat, population: population);
        var parts = PartsAt(seat: seat, tick: own.Tick);

        if (seat.PathCarriers.Length != seat.Carriers.Length) {
            seat.PathCarriers = new int[seat.Carriers.Length];
        }
        for (var position = 0; (position < seat.Carriers.Length); position++) {
            seat.PathCarriers[position] = seat.Carriers[position].Index;
        }
        if (counted) {
            Restores++;
            population.PredictedBodyParts(carriers: seat.PathCarriers, index: seat.Entry.Index, parts: parts);
            if (!expected.SequenceEqual(other: parts)) {
                InexactRestores++;
                for (var part = 0; (part < expected.Length); part++) {
                    if (expected[part] != parts[part]) { m_inexactParts[part]++; }
                }
                if (expected[^1] != parts[^1]) {
                    CountCarrierParts(population: population, seat: seat);
                }
            }
        }
        expected.CopyTo(destination: parts);
        seat.Path[PathIndex(tick: own.Tick)] = new PathTick(Applied: start, EngineTick: own.EngineTick, Lead: lead, Orientation: predicted.FixedOrientation, Position: predicted.FixedPosition, Shown: predicted.PresentedFixedPosition, Tick: own.Tick);
        seat.PathLive = true;
        seat.PathSource = source;
        seat.PathBody = predicted;
        seat.PathBodyIndex = seat.Entry.Index;
        seat.BaseTick = own.Tick;
        seat.TipTick = own.Tick;
        seat.CrossedAt = null;
        seat.CrossedReason = null;
        return null;
    }
    // Steps the seat's path from its tip to the target tick, each tick taking its batches by the schedule and stepping the
    // population through the authority's own tick of bodies, answering null, or the crossing that stops it at or before
    // the target. A crossing at or before the continuation's tick is one a replay from the continuation never steps
    // through, so the path goes on past it.
    private string? Extend(Seat seat, in WorldOwnBody own, WorldSeatSentInput sent, long lead, ulong target, WorldDefinition source, WorldPopulation population, IReadOnlyList<WorldPortalDoor> doors, ulong stepTicks, bool counted) {
        if ((seat.CrossedAt is { } before) && (before <= own.Tick)) {
            seat.CrossedAt = null;
            seat.CrossedReason = null;
        }
        if (seat.Resistance.Length != population.FieldRegions.Count) {
            seat.Resistance = new FixedQ4816[population.FieldRegions.Count];
        }

        var predicted = seat.PathBody!;
        var tip = seat.Path[PathIndex(tick: seat.TipTick)];
        var applied = tip.Applied;
        var position = tip.Position;
        var engineTick = tip.EngineTick;

        for (var tick = (seat.TipTick + 1UL); ((tick <= target) && (seat.CrossedAt is null)); tick++) {
            var taken = Schedule(applied: applied, lead: lead, sent: sent, tick: tick);
            // The interval the authority admits this tick's batches in (WorldTick's BeginInterval).
            var interval = new WorldInputInterval(tick, engineTick, stepTicks);

            if (taken != applied) {
                for (var serial = ((applied == NoBatch) ? sent.ForgottenSerial : (applied + 1L)); (serial <= taken); serial++) {
                    TakeInput(body: predicted, held: false, index: seat.PathBodyIndex, interval: interval, owner: seat.PathOwner, population: population, submission: sent.At(position: (int)(serial - sent.FirstSerial)).Submission);
                }
            } else if (applied != NoBatch) {
                TakeInput(body: predicted, held: true, index: seat.PathBodyIndex, interval: interval, owner: seat.PathOwner, population: population, submission: sent.At(position: (int)(applied - sent.FirstSerial)).Submission);
            }
            applied = taken;

            population.StepBodies(
                definition: source,
                regionResistance: seat.Resistance,
                stepStartEngineTick: engineTick,
                stepTicks: stepTicks,
                tick: tick
            );
            engineTick += stepTicks;
            if (counted) {
                StepsTaken++;
            }

            // A step through a door's glass is a crossing only the authority makes (it carries the body to the door's
            // counterpart, perhaps resized or into another world), so a prediction past one would steer the seat from a
            // body standing in the wall behind the glass: the seat steers from what was delivered until the crossing is.
            for (var index = 0; (index < doors.Count); index++) {
                var door = doors[index];

                if (WorldFaceRegion.Sweep(aperture: door.Aperture, from: position, to: predicted.FixedPosition).Crossed) {
                    seat.CrossedAt = tick;
                    seat.CrossedReason = $"the prediction reaches {source.Placements[door.Row].Id}/{door.Face.Face}, whose crossing the authority makes";
                    break;
                }
            }
            position = predicted.FixedPosition;
            population.PredictedBodyParts(carriers: seat.PathCarriers, index: seat.PathBodyIndex, parts: PartsAt(seat: seat, tick: tick));
            seat.Path[PathIndex(tick: tick)] = new PathTick(Applied: applied, EngineTick: engineTick, Lead: lead, Orientation: predicted.FixedOrientation, Position: position, Shown: predicted.PresentedFixedPosition, Tick: tick);
            seat.TipTick = tick;
        }

        return (((seat.CrossedAt is { } crossed) && (crossed <= target)) ? seat.CrossedReason : null);
    }
    // Replays the prediction just made from its continuation, uncounted, and compares the replay's tip with the path's:
    // the same crossing, or the same parts, batch and pose at the target. The replay becomes the path. Answers the
    // replay's crossing, or null.
    private string? CheckReplay(string? crossing, Seat seat, in WorldOwnBody own, long start, WorldSeatSentInput sent, long lead, ulong target, WorldDefinition source, WorldPopulation population, IReadOnlyList<WorldPortalDoor> doors, ulong stepTicks) {
        var path = seat.Path[PathIndex(tick: target)];

        PartsAt(seat: seat, tick: target).CopyTo(array: m_checkParts, index: 0);
        if (Restore(counted: false, lead: lead, own: in own, population: population, seat: seat, source: source, start: start) is { } refusal) {
            ReplayChecks++;
            ReplayMismatches++;
            return refusal;
        }

        var replayed = Extend(counted: false, doors: doors, lead: lead, own: in own, population: population, seat: seat, sent: sent, source: source, stepTicks: stepTicks, target: target);
        var tip = seat.Path[PathIndex(tick: target)];

        ReplayChecks++;
        if (!string.Equals(a: crossing, b: replayed, comparisonType: StringComparison.Ordinal) ||
            ((replayed is null) && (!PartsAt(seat: seat, tick: target).AsSpan().SequenceEqual(other: m_checkParts) || (tip.Applied != path.Applied) || (tip.Position != path.Position) || (tip.Orientation != path.Orientation)))) {
            ReplayMismatches++;
        }

        return replayed;
    }
    // Takes one sent batch as the authority takes a federated packet of the body's owner (WorldTick's federated intents):
    // admitted on the tick for the body and its owner, its presses at the times the authority's door admits them
    // (WorldInputOwner.PredictRemote), taken again with its movement and presses spent on a tick no newer one arrives,
    // folded onto the body's channels and written through the body's one owner-input door.
    private static void TakeInput(WorldBody body, WorldPopulation population, IntentSubmission submission, WorldInputInterval interval, int index, Principal owner, bool held) {
        var catalog = population.InputCatalog;

        if (submission.Input.Mapping >= catalog.Mappings.Length) {
            return;
        }

        var admitted = WorldAcceptedInput.Admitted(entityIndex: index, packet: in submission, principal: owner, tick: interval.Tick);

        if (held) {
            admitted = WorldAcceptedInput.HeldRepeat(admitted: in admitted, catalog: catalog);
        }

        var presses = WorldInputOwner.PredictRemote(admission: interval, batch: admitted.Input, catalog: catalog);
        var applied = WorldAcceptedInput.Fold(mapping: catalog.Mappings[admitted.Input.Mapping], presses: in presses, submission: in admitted, target: body.Channels);

        _ = body.TakeOwnerInput(applied: in applied);
    }
    // The private population of the delivered document: built once for each document whose contact, kits or motion
    // differ, never for a delivery that moved only state. Building one compiles the document's colliders and seeds a
    // store, so it runs on the thread pool (one build a seat, the population its own until it is adopted here): until
    // it is done the seat is not predicted and steers from what was delivered, as it does before its first answer.
    // A document that builds none is not tried again until another is delivered. Answers null, or why none is built.
    private string? TryPopulation(WorldDefinition definition, Seat seat) {
        if (ReferenceEquals(objA: seat.Definition, objB: definition)) {
            return ((seat.Population is not null) ? null : seat.PopulationRefusal);
        }

        if ((seat.Population is { } built) && (seat.Definition is { } before) &&
            WorldDocumentInputs.Changed(after: definition, before: before).Intersect(other: built.BuiltFrom).IsEmpty) {
            seat.Definition = definition;
            return null;
        }

        seat.PathLive = false;
        if (!ReferenceEquals(objA: seat.Building?.For, objB: definition)) {
            seat.Building?.Build.Cancel();

            var build = new BackgroundBuild<WorldPopulation>();

            build.Start(build: _ => BuildPopulation(definition: definition));
            seat.Building = (definition, build);
        }
        if (!seat.Building.Value.Build.TryTake(error: out var failure, result: out var population)) {
            return "the seat's private population is being built";
        }
        seat.Building = null;
        seat.Definition = definition;
        if (population is null) {
            seat.Population = null;
            seat.PopulationRefusal = $"the delivered document builds no population: {failure?.GetType().Name}: {failure?.Message}";
            return seat.PopulationRefusal;
        }
        seat.Population = population;
        seat.EntryBytes = default;
        seat.Decoded = false;
        PopulationsBuilt++;
        return null;
    }
    // Builds a prediction's population of a document, which no authority steps. Runs on the thread pool.
    private static WorldPopulation BuildPopulation(WorldDefinition definition) {
        var population = new WorldPopulation(definition: definition, fields: false);

        population.BindActionStateLane(
            arena: WorldSlotLanes.Seeded(definition: definition),
            definition: definition
        );
        return population;
    }
    private static bool TryDecode(in WorldOwnBody own, Seat seat) {
        if (seat.Decoded && own.Entry.Equals(other: seat.EntryBytes)) {
            return true;
        }

        seat.Decoded = WorldOwnBodyContinuation.TryResolve(continuation: out var continuation, entry: own.Entry, reason: out _);
        var image = (seat.Decoded ? continuation.Image : new WorldOwnBodyImage(Attached: [], Carriers: [], Entry: default));

        seat.Entry = image.Entry;
        seat.Attached = image.Attached;
        seat.Carriers = image.Carriers;
        seat.EntryBytes = own.Entry;
        seat.EntryPartsTaken = false;
        return seat.Decoded;
    }
}
