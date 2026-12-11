namespace Puck.World;

/// <summary>The reserved channels a world rule reads that only a world can answer — bodies, distance, line of sight,
/// navigation, screens, links, regions, the population — spelled beside the state-neutral channels of
/// <see cref="RuleFacts"/> and resolved by the same compiler. Every one carries the reserved name prefix no authored
/// row may use.</summary>
public static class WorldRuleFacts {
    /// <summary>The prefix; <c>$argmax:&lt;row&gt;</c> reads a keyed row's cells and yields the winning cell's key —
    /// not the winning value — as a body index. The genuinely new primitive: a rule can name a body. A row driving
    /// this channel is a convention, enforced at compile time (<c>RuleRefusal.ArgRowNotKeyed</c>) and at
    /// read time (a cell whose key does not parse as a non-negative index the population actually holds is simply
    /// excluded from consideration, never a hard refusal — the same "an ineligible candidate reads as absent, not an
    /// error" posture <see cref="MachinePrefix"/>'s unbooted-machine case already sets): author a keyed row whose
    /// cell keys are body indices spelled as plain integers (<c>"0"</c>, <c>"3"</c>, …) — e.g. a per-body
    /// <c>threat</c> tally — and <c>$argmax:threat</c> is "the body with the highest tally". Appending
    /// <c>:where:&lt;filterRow&gt;</c> admits only body indices whose numeric filter cell is nonzero. Ties resolve to the
    /// lowest eligible index, deterministically. An empty or entirely-ineligible row yields <c>-1</c> ("no body"),
    /// which composes with <see cref="DistancePrefix"/>/<see cref="LineOfSightPrefix"/>'s <c>argmax:&lt;row&gt;</c>
    /// body-reference token exactly as a literal <c>body:&lt;n&gt;</c> does — a spatial fact against "no body" simply
    /// never satisfies (see <c>WorldServer.ReadBodyDistance</c>'s sentinel).</summary>
    public const string ArgMaxPrefix = "$argmax:";
    /// <summary>The prefix; <c>$argmin:&lt;row&gt;</c> is <see cref="ArgMaxPrefix"/>'s dual — the body naming the
    /// smallest cell; it accepts the same optional <c>:where:&lt;filterRow&gt;</c> suffix.</summary>
    public const string ArgMinPrefix = "$argmin:";
    /// <summary>The prefix; <c>$bodyPosition:&lt;bodyRef&gt;:x|y|z</c> (<c>bodyPosition(each, y)</c> in <c>.puck</c>)
    /// reads one world axis of the named body's live position, in metres, as the
    /// <see cref="Puck.Maths.FixedQ4816"/> the body's own step left it this tick (rules evaluate after every body has
    /// advanced). A gate compares it against an authored bound — <c>bodyPosition(body, 0, y) &lt; -40</c> is "she has
    /// fallen out of the world" — so a world recovers a fallen body with an ordinary <c>pose</c> effect. A reference
    /// resolving to no live body reads <c>0</c>, the origin, the convention <see cref="BodyStatePrefix"/> sets. An axis
    /// other than <c>x</c>, <c>y</c> or <c>z</c> is refused by name
    /// (<see cref="WorldRuleRefusal.BodyPositionMalformed"/>).</summary>
    public const string BodyPositionPrefix = "$bodyPosition:";
    /// <summary>The prefix; <c>$bodyForward:&lt;bodyRef&gt;:x|y|z</c> (<c>bodyForward(each, x)</c> in <c>.puck</c>) reads
    /// one world axis of the named body's forward direction (its local -Z under its live orientation), a unit vector, so
    /// a rule places something ahead of a body: a ping where it faces. A reference resolving to no live body reads
    /// <c>0</c>.</summary>
    public const string BodyForwardPrefix = "$bodyForward:";
    /// <summary>The prefix; <c>$bodyState:&lt;bodyRef&gt;:&lt;slot&gt;</c> (<c>bodyState(each, fuel)</c> in
    /// <c>.puck</c>) reads one of the named body's action-state slots, declared in <c>state.body</c> or
    /// <c>state.identity</c>: a counter's value, or a timer's remaining seconds
    /// (<see cref="WorldBodyStateReads.Presented"/>). A rule reads the value the body's own step left this tick, since
    /// rules evaluate after every body has advanced; a reference resolving to no live body reads <c>0</c>. The slot is
    /// resolved by name at compile time and refused by name when the world declares none
    /// (<see cref="WorldRuleRefusal.BodyStateMalformed"/>).</summary>
    public const string BodyStatePrefix = $"${WorldBodyStateReads.ChannelName}:";
    /// <summary>The prefix; <c>$channel:&lt;seat&gt;|&lt;bodyRef&gt;:&lt;channelName&gt;</c> reads a 1-based local seat's
    /// or a human-occupied body's current value of
    /// a declared <c>channels[]</c> row as its body integrates it that tick — the drained
    /// <c>CommandSnapshot</c> read folded with co-driving contributions and the admitted held
    /// overlay (the path a held sample such as a probe axis reaches a channel by), the same value <c>body.channels</c>
    /// reports as <c>composed</c>. The value rides the channel's own native <see cref="Puck.Maths.FixedQ4816"/>
    /// domain unchanged — a bipolar/unipolar channel's <c>1</c> is already "fully pressed/1.0", so an authored
    /// <c>compareState($channel:1:portal, greaterOrEqual, 1)</c> needs no rescale, unlike <see cref="ParkedPrefix"/>/
    /// <see cref="MachinePrefix"/>'s raw integer counts. Deterministic by construction: every contributor is the
    /// tick's own replay input. <c>seat</c> is bounds-checked at compile time against <c>population.localSeats</c>, or
    /// <c>bodyRef</c> against <c>population.capacity</c>;
    /// <c>channelName</c> against the declared <c>channels[]</c> rows. An unseated, absent or non-human body reads <c>0</c> — the
    /// convention <see cref="ParkedPrefix"/>/<see cref="MachinePrefix"/>/<see cref="RegionPrefix"/> already set.</summary>
    public const string ChannelPrefix = "$channel:";
    /// <summary>The prefix; <c>$clock:&lt;music&gt;:phaseError</c> reads the signed tick distance from the world's
    /// musical clock's current position to the nearest beat — positive after the beat, negative ahead of the next
    /// one, magnitude at most half a beat. A hit window is an ordinary <c>compareState</c> range over it (no
    /// dedicated effect or asset family): the same read at every firing tick a kit action's own edge trigger stamps
    /// a state cell for. <c>music</c> must name the document's declared music row (the only clock a world may
    /// author); a world with none has no clock to read and the operand refuses at compile time.</summary>
    public const string ClockPrefix = "$clock:";
    /// <summary>The prefix; <c>$curvePoint:&lt;curve&gt;:x|y|z:&lt;distance&gt;</c> (<c>curvePoint(road, y, d)</c> in
    /// <c>.puck</c>) reads one world axis of the point a <c>curves</c> row reaches at an arc distance along it, in metres,
    /// sampled through the row's one compiled form (<see cref="WorldCurveRow.Compiled"/>) — the same sampler the camera
    /// <c>path</c> op and the producer's <c>curve</c> target read. The distance is a fixed-point expression evaluated per
    /// read, measured along the three-dimensional curve; outside <c>[0, curveLength]</c> it clamps to the ends of an open
    /// curve and wraps round a closed one. The read is exact in Q48.16 and allocates nothing. The distance comes last
    /// because the colon spelling carries an expression only as a channel's final argument. The curve is named by its
    /// row name and resolved when the rule compiles; an unknown name, an axis other than <c>x</c>, <c>y</c> or
    /// <c>z</c>, or a missing distance is refused by name (<see cref="WorldRuleRefusal.CurveMalformed"/>).</summary>
    public const string CurvePointPrefix = "$curvePoint:";
    /// <summary>The prefix; <c>$curveDirection:&lt;curve&gt;:x|y|z:&lt;distance&gt;</c> (<c>curveDirection(road, x, d)</c>
    /// in <c>.puck</c>) reads one world axis of the unit tangent at an arc distance along a <c>curves</c> row, pointing the
    /// way the distance grows — <see cref="CurvePointPrefix"/>'s reading of direction rather than place, with its
    /// distance, clamping and refusals.</summary>
    public const string CurveDirectionPrefix = "$curveDirection:";
    /// <summary>The prefix; <c>$curveLength:&lt;curve&gt;</c> (<c>curveLength(road)</c> in <c>.puck</c>) reads a
    /// <c>curves</c> row's whole arc length along the three-dimensional curve, in metres: the distance at which
    /// <see cref="CurvePointPrefix"/> reaches an open curve's end or a closed curve's start again.</summary>
    public const string CurveLengthPrefix = "$curveLength:";
    /// <summary>The prefix; <c>$curveStation:&lt;curve&gt;:&lt;point&gt;</c> (<c>curveStation(path, 3)</c> in <c>.puck</c>)
    /// reads the arc distance, in metres, at which a <c>curves</c> row passes its authored point or knot number
    /// <c>&lt;point&gt;</c> (a whole number from 0), measured as <see cref="CurvePointPrefix"/> measures, so a rule can
    /// time what it does by where the curve meets the places its author named. A closed curve's point count reads its
    /// whole length. The point is fixed when the rule compiles; one past the curve's last is refused by name
    /// (<see cref="WorldRuleRefusal.CurveMalformed"/>).</summary>
    public const string CurveStationPrefix = "$curveStation:";
    /// <summary>The prefix; <c>$distance:&lt;bodyRefA&gt;:&lt;bodyRefB&gt;</c> reads the live straight-line distance
    /// between two named bodies — each a <c>body:&lt;n&gt;</c> literal 0-based index (the floor) or an
    /// <c>argmax:&lt;row&gt;</c>/<c>argmin:&lt;row&gt;</c> body reference (the entity-addressable widening — see
    /// <see cref="ArgMaxPrefix"/>), so <c>$distance:argmax:threat:body:3</c> gates on "how far is the highest-threat
    /// body from body 3". A within-range gate is spelled directly through the same comparand vocabulary every other
    /// operand uses — <c>compareState($distance:body:0:body:3, lessOrEqual, 5.0)</c> — rather than a second reserved
    /// channel duplicating the threshold. Either body ref resolving to no live body (an out-of-range index, an
    /// inactive slot, or an empty argmax/argmin row) reads as the engine's largest representable
    /// <see cref="Puck.Maths.FixedQ4816"/> — "infinitely far" — so a within-range gate correctly stays closed rather
    /// than spuriously opening the way a naive zero-reads-as-absent would (the opposite convention from
    /// <see cref="MachinePrefix"/>/<see cref="RegionPrefix"/>, deliberately: those measure "how much", where zero is
    /// a correct neutral count, while a spatial gate's neutral-for-absence value must never read as "close").</summary>
    public const string DistancePrefix = "$distance:";
    /// <summary>The prefix; <c>$engaged:&lt;bodyRef&gt;:&lt;screen&gt;</c> (<c>engaged(each, 0)</c> in <c>.puck</c>) reads
    /// <c>1</c> while the named body's participant holds a control application onto the declared screen
    /// <c>screen</c>, captured or mirrored, and <c>0</c> otherwise; a reference resolving to no live body reads
    /// <c>0</c>. Rules read the application set the tick's engage and leave probes left, so a rule sees an engagement
    /// on the tick it lands. A screen index the document declares no screen at is refused by name
    /// (<see cref="WorldRuleRefusal.EngagedMalformed"/>). A tabletop's engagement reads through
    /// <c>$board:engaged:</c>.</summary>
    public const string EngagedPrefix = "$engaged:";
    /// <summary>The prefix; <c>$fact:&lt;bodyRef&gt;:&lt;fact&gt;</c> reads <c>1</c> while the named body's live
    /// <c>BodyFacts</c> bit holds (<c>Grounded</c>, <c>Airborne</c>, <c>Rising</c>, <c>Falling</c>, …) and <c>0</c>
    /// otherwise; a reference resolving to no live body reads <c>0</c>.</summary>
    public const string FactPrefix = "$fact:";
    /// <summary>The prefix; <c>$kinematics:&lt;bodyRef&gt;:&lt;witness&gt;</c> (<c>kinematics(body, 0, stepUps)</c> in
    /// <c>.puck</c>) reads one of the kinematic witnesses the named body's own step keeps
    /// (<see cref="WorldKinematicsWitness"/>, spelled as <see cref="WorldKinematicsVocabulary"/> names them): a count as
    /// an integer, a time in seconds or a length in metres as a fixed-point value, each a total or high-water mark over
    /// the body's life. A rule reads the value the body's step left this tick; a reference resolving to no live body
    /// reads <c>0</c>. A name the vocabulary does not declare is refused by name
    /// (<see cref="WorldRuleRefusal.KinematicsMalformed"/>).</summary>
    public const string KinematicsPrefix = "$kinematics:";
    /// <summary>The prefix; <c>$fired:&lt;bodyRef&gt;:&lt;channel&gt;:tick|time</c> (<c>fired(each, guard, time)</c> in
    /// <c>.puck</c>) reads when the press action the named body's kit binds to a channel last fired: <c>tick</c> the
    /// authority tick, as an integer, and <c>time</c> the fraction of that tick at the press's admitted instant inside
    /// it, as a fixed-point value in <c>[0, 1)</c>: the coordinates a strike meeting's <c>tick</c> and <c>time</c> are
    /// read in, so a rule grades a press against a meeting by subtracting one from the other. A body whose action has not
    /// fired, or a reference resolving to no live body, reads tick <c>-1</c> and time <c>0</c>. A channel the document
    /// does not declare, or a last part other than <c>tick</c> or <c>time</c>, is refused by name
    /// (<see cref="WorldRuleRefusal.FiredMalformed"/>).</summary>
    public const string FiredPrefix = "$fired:";
    /// <summary>The prefix; <c>$net:&lt;placementId&gt;:&lt;reading&gt;</c> reads one reading of the net a placement's
    /// net facet carries (<see cref="WorldPlacementNet"/>), as its latest step left it (<see cref="WorldNetReading"/>,
    /// spelled as <see cref="WorldNetVocabulary"/> names them): its deepest deflection from rest in metres as a
    /// fixed-point value, or whether it is awake, how many bodies hold it and how many body volumes lean on it, as
    /// integers. A placement carrying no net is refused by name (<see cref="WorldRuleRefusal.NetMalformed"/>).</summary>
    public const string NetPrefix = "$net:";
    /// <summary>The reserved channel reading one fact on the identity a body drives under:
    /// <c>$identity:&lt;bodyRef&gt;:&lt;fact&gt;</c>, answered from the world's <see cref="WorldIdentityFactLane"/>.</summary>
    public const string IdentityPrefix = "$identity:";
    /// <summary>The prefix; <c>$record:&lt;bodyRef&gt;:&lt;pool&gt;:&lt;slot&gt;:&lt;field&gt;[:&lt;text&gt;]</c>
    /// (<c>record(body, 0, marks, $each, x)</c> in <c>.puck</c>) reads one field of the live instance in a slot of a
    /// record pool on the identity the named body drives under (<see cref="IdentityRecordOperand"/>): an Int field as its
    /// integer, a Fixed field as itself, a flag as 0 or 1, and a text field compared with the trailing text as 1 when
    /// equal and 0 otherwise. The slot is a non-negative literal or <c>$each</c>, the swept key read as a slot index. It
    /// reads absent for a body under no identity, an empty slot, a pool or field the identity does not hold, or a text
    /// field read with no text. The pool and field live on the identity's own document, which a world's compile cannot
    /// read, so they are checked as names only.</summary>
    public const string RecordPrefix = "$record:";
    /// <summary>The prefix; <c>$recordFind:&lt;bodyRef&gt;:&lt;pool&gt;:&lt;keyField&gt;:&lt;value&gt;[:&lt;field&gt;]</c>
    /// (<c>recordFind(each, quests, quest, lanternLit, step)</c>) reads, as <see cref="RecordPrefix"/> reads a slot's, a
    /// field of the lowest live instance of a pool whose key field holds the literal (read as that field's own kind); with
    /// no field named, it reads that instance's slot, or <c>-1</c> for none.</summary>
    public const string RecordFindPrefix = "$recordFind:";
    /// <summary>The prefix; <c>$recordCount:&lt;bodyRef&gt;:&lt;pool&gt;[:&lt;keyField&gt;:&lt;value&gt;]</c> counts the live
    /// instances of a pool on the identity a body drives under, or those whose key field holds the literal: <c>0</c> for a
    /// body under no identity or a pool the identity does not hold.</summary>
    public const string RecordCountPrefix = "$recordCount:";
    /// <summary>The prefix; <c>$recordFree:&lt;bodyRef&gt;:&lt;pool&gt;</c> reads the slot the next claim of a pool on the
    /// identity a body drives under takes, or <c>-1</c> when the pool is full or the body has no identity.</summary>
    public const string RecordFreePrefix = "$recordFree:";
    /// <summary>The reserved channel reading whether the principal holding a body is a member of a group the world's
    /// <c>groups</c> section declares: <c>$inGroup:&lt;bodyRef&gt;:&lt;group&gt;</c> (<see cref="GroupMemberOperand"/>).</summary>
    public const string InGroupPrefix = "$inGroup:";
    /// <summary>The reserved channel reading the index of the body a reference names: <c>$bodyIndex:&lt;bodyRef&gt;</c>,
    /// the index a cell holds or the one a sweep bound, so a rule compares two bodies by their indices
    /// (<see cref="BodyIndexOperand"/>).</summary>
    public const string BodyIndexPrefix = "$bodyIndex:";
    /// <summary><c>$influence:&lt;channel&gt;:&lt;placementId&gt;</c> counts distinct other placements covering
    /// the target with the named influence. An optional read key addresses a dealt child of the named template.
    /// Channels are opaque shared labels, so importing a module does not rename them. A missing child reads absent.</summary>
    public const string InfluencePrefix = "$influence:";
    /// <summary>The prefix; <c>$los:&lt;bodyRefA&gt;:&lt;bodyRefB&gt;</c> reads <c>1</c> when solid world geometry
    /// leaves the sight-offset segment between two named bodies (the same body-reference grammar
    /// <see cref="DistancePrefix"/> uses) unobstructed, <c>0</c> otherwise — the same
    /// <c>Server.WorldPopulation.HasLineOfSight</c> primitive a sensed target's <c>RequiresLineOfSight</c> already
    /// rides, called directly. Either body ref resolving to no live body reads as <c>0</c> (no sight line to
    /// nothing) — the ordinary "absent reads as the falsy/neutral value" convention, unlike
    /// <see cref="DistancePrefix"/>'s deliberately-inverted sentinel (a boolean has no "too far" failure mode to
    /// guard against).</summary>
    public const string LineOfSightPrefix = "$los:";
    /// <summary>The prefix; <c>$link:&lt;adjacencyName&gt;</c> reads how many simulation ticks have passed since the
    /// named <c>adjacencies</c> row last received a delivered neighbour refresh — <c>0</c> the tick a refresh landed,
    /// rising by one per tick while nothing arrives. The neutral-falsy convention
    /// <see cref="MachinePrefix"/>/<see cref="RegionPrefix"/>/<see cref="ParkedPrefix"/> already set: an edge whose
    /// <c>WorldAdjacency.LivenessGraceSeconds</c> is unauthored (liveness sensing disabled) reads <c>0</c>
    /// forever, so a staleness gate (<c>compareState($link:north, greaterOrEqual, 240)</c>) stays closed rather than
    /// spuriously opening.
    /// <para>The argument is an <c>adjacencies</c> row name, refused at compile time
    /// (<c>WorldRuleRefusal.LinkChannelMalformed</c>) when no such row is declared. Unrelated to the machine
    /// cable groups (<c>screen.link</c>, <c>WorldMachineCable</c>); this channel names a federation
    /// seam.</para>
    /// <para>Both this value and the <c>linkEstablished</c>/<c>linkDropped</c> event family derive from the taped
    /// per-tick delivery-refresh observations, so a replay reproduces a rule gated on it — see
    /// <c>Server.WorldEventFeed</c>'s own remarks for the exact taped boundary.</para></summary>
    public const string LinkPrefix = "$link:";
    /// <summary>The prefix; <c>$machine:&lt;screen&gt;:&lt;address&gt;</c> compares one byte (0..255) read live off a
    /// declared <c>WorldScreen</c>'s booted machine — the same <c>IWorldMachineMemoryPeek.TryPeek</c> primitive
    /// <c>WorldAddonMemoryWatch</c> already rides, called directly instead of accumulated as a change event. A
    /// screen with no booted machine (or no memory-peek capability) reads as 0, the same "reads as zero rather than
    /// throwing" precedent a vanished state row already follows — never a hard refusal, since the machine can boot on
    /// a later tick. Each read addresses one byte.</summary>
    public const string MachinePrefix = "$machine:";
    /// <summary>The prefix; <c>$nav:&lt;bodyRef&gt;:&lt;facet&gt;</c> reads one body's live route state. Facets are
    /// <c>hasPath</c>, <c>active</c>, <c>arrived</c>, <c>unreachable</c>, <c>pending</c>, <c>capacity</c>, and <c>remaining</c> waypoints.</summary>
    public const string NavigationPrefix = "$nav:";
    /// <summary>The prefix; <c>$nearest:&lt;bodyRef&gt;:&lt;row&gt;</c> yields the index of the active body nearest to
    /// <c>bodyRef</c> (itself excluded) whose cell in the keyed <c>row</c> reads nonzero — "the closest enemy" when
    /// <c>row</c> tags enemies — or <c>-1</c> when no such body exists. Ties resolve to the lowest index. The body
    /// reference takes the same tokens <see cref="DistancePrefix"/> takes.</summary>
    public const string NearestPrefix = "$nearest:";
    /// <summary>The prefix; <c>$target:&lt;bodyRef&gt;:&lt;row&gt;:&lt;range&gt;:&lt;halfAngleDegrees&gt;[:&lt;currentBodyRef&gt;]</c>
    /// (<c>target(each, lockable, 12, 50)</c> in <c>.puck</c>) is the target query: the body a lock-on picks among
    /// those whose cell in the keyed <c>row</c> reads nonzero, within <c>range</c> metres of <c>bodyRef</c> and within
    /// <c>halfAngleDegrees</c> of its planar forward axis (<see cref="WorldTargetEnvelope"/>). With a current body
    /// reference it cycles to the next candidate to the right, so a press steps through what stands in view. Yields
    /// <c>-1</c> when no candidate qualifies. The tag row is the author's statement of what can be targeted.</summary>
    public const string TargetPrefix = "$target:";
    /// <summary>The prefix a cell KEY may carry to address a row by a genuine (observer, subject) pair rather than
    /// one body: <c>$pair:&lt;bodyRefA&gt;:&lt;bodyRefB&gt;</c> resolves, at every read and every firing, to the
    /// composite key <c>"&lt;a&gt;_&lt;b&gt;"</c> (underscore, since <see cref="CellName"/> reserves <c>:</c>)
    /// the two live body references (the same grammar <see cref="DistancePrefix"/>/<see cref="LineOfSightPrefix"/>
    /// spend both halves on — a literal <c>body:&lt;n&gt;</c>, an <c>argmax:&lt;row&gt;</c>/<c>argmin:&lt;row&gt;</c>
    /// reduction, a <c>cell:&lt;row&gt;:&lt;key&gt;</c> indirection, or a bound <c>each</c>/<c>left</c>/<c>right</c>)
    /// resolve to — so a keyed row can hold one cell PER PAIR (an observer's own impression of one particular
    /// subject) instead of one cell per body. <c>(a, b)</c> and <c>(b, a)</c> name different cells: the pair is
    /// directed, exactly as "how much A trusts B" and "how much B trusts A" are two different numbers. Admitted
    /// everywhere <see cref="RuleFacts.CellKeyPrefix"/> is — a <c>compareState</c> <c>key</c>/<c>comparandKey</c>, a
    /// world-scope effect's <c>key</c>/<c>fromKey</c>, a flock affinity's own key — because both resolve through the
    /// same <c>CompiledCellRef</c> indirection carrier.</summary>
    public const string PairKeyPrefix = "$pair:";
    /// <summary>The prefix; <c>$parked:&lt;bodyRef&gt;</c> reads the remaining reconnect-grace ticks for one named
    /// body — the same body-reference grammar <see cref="DistancePrefix"/>/<see cref="LineOfSightPrefix"/> use
    /// (<c>body:&lt;n&gt;</c> or <c>argmax:&lt;row&gt;</c>/<c>argmin:&lt;row&gt;</c>), so it composes with them
    /// directly: <c>$parked:argmax:threat</c> asks "is the highest-threat body currently parked", and an authored
    /// gate can combine it with a <c>$distance:</c>/<c>$los:</c> conjunct against the same body reference in one
    /// <c>all</c> predicate. A body that is not parked, or resolves to no live body at all, reads <c>0</c> — the
    /// ordinary "absent/inapplicable reads as the neutral falsy value" convention <see cref="MachinePrefix"/>/
    /// <see cref="RegionPrefix"/> already set, appropriate here because a "parked long enough" gate
    /// (<c>compareState($parked:body:3, greaterOrEqual, 60)</c>) must stay closed for a body that was never parked,
    /// not spuriously open. See <c>Server.WorldPopulation</c>'s park-with-grace remarks for what marks a body parked
    /// and how the deadline is authored (<c>population.reconnectGraceSeconds</c>).</summary>
    public const string ParkedPrefix = "$parked:";
    /// <summary>Reads <c>1</c> when every active rigid body (a kit authoring <c>rigid</c>) currently latches
    /// <see cref="Puck.Physics.Motion.ActionFact.Resting"/>, <c>0</c> otherwise — vacuously <c>1</c> when the world
    /// authors no rigid body, so a turn-waiting rule composes without a special case for a world that never wired one
    /// in. A carried rigid body is never quiescent. The optional second argument in
    /// <c>physics(quiescent, placementRow)</c> scopes the read to that keyed row's authored placement keys, compiled
    /// to ordinals; its cell values do not filter membership. A replay scope name selects its stable body ordinals.
    /// A name shared by a state row and a replay scope is ambiguous and refused.</summary>
    public const string PhysicsQuiescent = "$physics:quiescent";
    /// <summary>The prefix; <c>$pointer:&lt;seat&gt;:&lt;screenIndex&gt;:x|y|on</c> reads the 1-based local seat's pointer
    /// ray, carried in its intent this tick, mapped through the declared screen's row in fixed point — the row's face
    /// frame and glass bezel against a one-by-one source (<see cref="WorldScreenMappings.Normalized"/>), so the mapping
    /// comes from document data alone and a host-computed hit is never trusted. <c>x</c> and <c>y</c> are the
    /// source-normalized fractions, <c>x</c> right and <c>y</c> down, in <c>[0, 1)</c> in the channel's native
    /// <see cref="Puck.Maths.FixedQ4816"/> domain; a rule that wants pixels multiplies by a resolution it knows.
    /// <c>on</c> is <c>1</c> while the ray lands on the source and <c>0</c> otherwise — off the face, on the bezel,
    /// parallel to or behind the screen, or no ray at all — and <c>x</c> and <c>y</c> read <c>0</c> whenever
    /// <c>on</c> does. An unseated seat reads <c>0</c>, the convention <see cref="ChannelPrefix"/> sets.
    /// <c>seat</c> is bounded at compile time by <c>population.localSeats</c>, <c>screenIndex</c> must name a declared
    /// screen whose <c>route.input</c> is <c>Simulation</c>, and anything else is refused by name
    /// (<c>WorldRuleRefusal.PointerMalformed</c>, <c>WorldRuleRefusal.ScreenUnknown</c>).</summary>
    public const string PointerPrefix = "$pointer:";
    /// <summary>The prefix; <c>$producer:&lt;bodyRef&gt;:held|possessed|down</c> (<c>producer(each, possessed)</c> in
    /// <c>.puck</c>) reads <c>1</c> while the named body's producer stands down for that reason and <c>0</c> otherwise:
    /// <c>held</c> while a rule holds it (<see cref="WorldEffect.HoldProducer"/>), <c>possessed</c> while a participant
    /// drives it, <c>down</c> for either. A hold reads from the firing that delivers it onward; possession is settled
    /// at the end of each tick, after the rules, so rules read it from the tick after a route reaches the body. A
    /// reference resolving to no live body reads <c>0</c>.</summary>
    public const string ProducerPrefix = "$producer:";
    /// <summary>The prefix; <c>$carry:&lt;bodyRef&gt;:carrying|carriedBy</c> (<c>carry(each, carrying)</c> in
    /// <c>.puck</c>) reads the population index of the body the named body carries, or of the body carrying it, and -1
    /// for none or for a reference resolving to no live body: the carry relationship itself
    /// (<see cref="WorldEffect.CarryBody"/>, <see cref="WorldEffect.ReleaseCarried"/>), read from the firing that changes
    /// it onward, so a rule never keeps a copy of it in a register.</summary>
    public const string CarryPrefix = "$carry:";
    /// <summary>Compares the world's own live active-population count.</summary>
    public const string Population = "$population";
    /// <summary>The prefix; <c>$region:&lt;placementId&gt;</c> compares that placement's live region occupant count —
    /// the same count the world-events feed already tracks per tick, read rather than duplicated.</summary>
    /// <remarks><b>Does not collapse into <see cref="DistancePrefix"/>.</b> A <c>WorldPlacementRegion</c> is
    /// geometrically a sphere (<c>Radius</c> from the placement's own position), so "is body N inside the region"
    /// alone would in fact reduce to a distance test the distance primitive can express. The count this channel reads
    /// does not: it is an aggregate over the whole active population (however many of up to 4096 bodies currently sit
    /// inside), while <see cref="DistancePrefix"/>/<see cref="LineOfSightPrefix"/> only ever name two fixed bodies —
    /// there is no "for every active body" quantifier in the rule vocabulary, and this channel's O(1) read is a cached
    /// counter <c>Server.WorldEventFeed</c> already maintains incrementally as bodies cross the boundary, never
    /// recomputed. Replacing it with the distance primitive would mean scanning up to 4096 bodies' distances per rule
    /// per tick to recover a number the engine already tracks for free — a real regression for the one consumer that
    /// exists today. Kept as its own case, deliberately.</remarks>
    public const string RegionPrefix = "$region:";
    /// <summary>The prefix; <c>$upright:&lt;bodyRef&gt;</c> reads one named body's own up axis (its local +Y rotated
    /// by its live orientation) dotted against the world up its gravity opposes — <c>1</c> standing exactly upright,
    /// <c>0</c> lying exactly on its side, negative past horizontal — the same single-body-reference grammar
    /// <see cref="ParkedPrefix"/> spends. A gate compares it directly against an authored cosine threshold
    /// (<c>compareState($upright:body:12, greaterOrEqual, 0.866)</c> admits up to 30 degrees of tilt) rather than a
    /// second reserved channel duplicating the angle — the tabletop primitive's own worked use is gating a piece's
    /// board occupancy derive on this so a knocked-over piece reads as displaced rather than occupying its last
    /// resolved cell. A body reference resolving to no live body reads <c>1</c> (perfectly upright) — the neutral
    /// value for an absent body, since nothing about "no body" should ever read as knocked over.</summary>
    public const string UprightPrefix = "$upright:";

    /// <summary>Returns the kind a channel reads as when its spelling alone decides it, with no document to resolve
    /// against: a net's reading (<see cref="NetPrefix"/>, by <see cref="WorldNetVocabulary.KindOf"/>) or a body's
    /// kinematic witness (<see cref="KinematicsPrefix"/>, by <see cref="WorldKinematicsVocabulary.KindOf"/>), each named
    /// by the channel's last part. A test's lowering records such a read beside the rows its gate read.</summary>
    /// <param name="channel">The channel's spelling.</param>
    /// <param name="kind">The kind, when the method returns <see langword="true"/>.</param>
    /// <returns><see langword="false"/> for any other channel, or a reading or witness no vocabulary declares.</returns>
    public static bool TryKindOfSpelling(string channel, out CellKind kind) {
        ArgumentNullException.ThrowIfNull(argument: channel);
        kind = CellKind.Int;

        var last = channel[(channel.LastIndexOf(value: ':') + 1)..];

        if (channel.StartsWith(value: NetPrefix, comparisonType: StringComparison.Ordinal) &&
            WorldNetVocabulary.TryResolve(name: last, reading: out var reading)) {
            kind = WorldNetVocabulary.KindOf(reading: reading);
            return true;
        }
        if (channel.StartsWith(value: KinematicsPrefix, comparisonType: StringComparison.Ordinal) &&
            WorldKinematicsVocabulary.TryResolve(name: last, witness: out var witness)) {
            kind = WorldKinematicsVocabulary.KindOf(witness: witness);
            return true;
        }
        if (channel.StartsWith(value: FiredPrefix, comparisonType: StringComparison.Ordinal) && (last is "tick" or "time")) {
            kind = ((last == "time") ? CellKind.Fixed : CellKind.Int);
            return true;
        }
        return false;
    }
}
