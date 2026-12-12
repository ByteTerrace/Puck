// GENERATED FILE — do not hand-edit.
// Written by `puck schema` from the puck.world.definition.v1 schema bundle; `puck schema --check` fails when it
// no longer matches the schema.
// Source bundle: schemaVersion=puck.world.definition.v1 generator=Puck.World.WorldSchema

/**
 * The definition of this world — the aggregate describing what the world is, distinct from the live session state that plays in it. It gathers named spawn points (SpawnPoints), motion defaults (Motion), and render-lever defaults and quality presets (Render). Every consumer takes it by construction.
 */
export type WorldDefinition = {
  /**
   * The locomotion speeds a stand-in with no seated profile advances on; absent, stand-ins barely move.
   */
  motion?: WorldMotionDefaults | null;
  /**
   * The named spawn poses seats and population policies place bodies at; absent, one implicit point at the world origin is declared.
   */
  spawnPoints?: WorldSpawnPoint[] | null;
  /**
   * The render levers the world boots with and its quality presets; absent, every lever is inert and no preset is offered.
   */
  render?: WorldRenderDefaults | null;
  /**
   * The diegetic screens standing in the world, each showing a machine, a view or a picture.
   */
  screens?: (WorldScreen | null)[] | null;
  /**
   * The screen materials screens and creation faces name; absent, every screen draws its picture untreated.
   */
  screenMaterials?: (WorldScreenMaterial | null)[] | null;
  /**
   * The placeable cameras a view screen renders the world from.
   */
  cameras?: (WorldCamera | null)[] | null;
  /**
   * The census: how many local seats, network players and simulated bodies the world holds, and how they are placed and varied.
   */
  bodies?: WorldBodiesDefaults | null;
  /**
   * The player-profile seed palette and picker tuning a new seat starts from.
   */
  seatDefaults?: WorldPlayerDefaults | null;
  /**
   * The world's input channels, the movement and action set every binding and kit names; the engine declares none of its own.
   */
  channels?: (WorldChannel | null)[] | null;
  /**
   * The input families a seat switches between and which of them may hold at once.
   */
  inputModes?: WorldInputModes | null;
  /**
   * How much input each owner retains and how late an input may arrive and still count.
   */
  inputHistory?: WorldInputHistory | null;
  /**
   * Named input patterns (taps, holds, chords, sequences) that match over each owner's recent input.
   */
  inputPatterns?: (WorldInputPattern | null)[] | null;
  /**
   * The named per-body target registers and the envelopes a designation into them must stay within.
   */
  targetRegisters?: (WorldTargetRegister | null)[] | null;
  /**
   * The fixed-phase body motion programs kits select by name.
   */
  bodyMotionPrograms?: (BodyMotionProgram | null)[] | null;
  /**
   * The locomotion kits bodies are built from, and the policy that deals them to bodies.
   */
  kits?: WorldKitsSection | null;
  /**
   * The kit every seat body is built from; absent, the sole declared kit when exactly one is declared.
   */
  defaultSeatKit?: string | null;
  /**
   * The addon modules the world mounts, each pinned by its content hash.
   */
  addons?: (WorldAddonRow | null)[] | null;
  /**
   * Per-world overlays on the standard input bindings.
   */
  bindingOverlays?: (WorldBindingOverlay | null)[] | null;
  /**
   * Where the world keeps durable identity and saves; absent, identity is declined.
   */
  storage?: WorldStorageDefaults | null;
  /**
   * The creations the world can place, each a shape a placement row instantiates.
   */
  prototypes?: (WorldPrototype | null)[] | null;
  /**
   * The placed creation instances and the policy for growing and moving them live. An authored document's instanced rows stand once an instance before any reader meets them (TryStand, run by the authored parse).
   */
  placements?: WorldPlacementsSection | null;
  /**
   * The placeable speakers sound plays from.
   */
  speakers?: (WorldSpeaker | null)[] | null;
  /**
   * The tunes the world can play.
   */
  tunes?: (WorldTune | null)[] | null;
  /**
   * The synthesizer patches tunes and cues play through.
   */
  patches?: (WorldPatch | null)[] | null;
  /**
   * The audio host settings; absent, the world is silent.
   */
  audio?: WorldAudioDefaults | null;
  /**
   * The contact solver's tuning: skin, iterations, slope limit and which contact each body uses. A world with bodies must author it.
   */
  collision?: WorldCollision | null;
  /**
   * The gravitational field bodies fall in.
   */
  gravity?: WorldGravity | null;
  /**
   * How the world presents itself when it boots windowed; absent, it presents nothing.
   */
  host?: WorldHostDefaults | null;
  /**
   * How the window is composed into views for the seats. A world with bodies must author it.
   */
  views?: WorldViewDefaults | null;
  /**
   * The appearances bodies wear, and the policy that deals them to bodies.
   */
  looks?: WorldLooksSection | null;
  /**
   * Named second-order follower rows (spring, damping, response) that looks, camera booms, kits and state cells name to ease toward a target.
   */
  dynamics?: (DynamicsRow | null)[] | null;
  /**
   * Grant rows that add to the permissions the world starts with.
   */
  grants?: WorldGrant[] | null;
  /**
   * The heads-up display: whether it shows, its cursor and its panels.
   */
  hud?: WorldHudSection | null;
  /**
   * The icon repertoire the HUD and bindings draw from.
   */
  icons?: WorldIconographySection | null;
  /**
   * The interface surfaces: retained UI trees a host lays out for each reader.
   */
  interface?: WorldInterfaceSection | null;
  /**
   * The world's state: its rows and cells, body and identity state, lattices, spaces, enums, families, records and pools.
   */
  state?: WorldStateSection | null;
  /**
   * How long a participant's input may be held, by default and per participant; absent, nothing is held.
   */
  inputHold?: WorldInputHoldAuthoring | null;
  /**
   * The colors, type and spacing the world's interface uses; absent, the engine's neutral theme.
   */
  theme?: WorldThemeSection | null;
  /**
   * Marker rows: icon chips, and optional rings, the world shows over the rows they follow.
   */
  markers?: (WorldMarkerRow | null)[] | null;
  /**
   * Haptic pulses a pad plays when the world names them.
   */
  haptics?: (WorldHapticRow | null)[] | null;
  /**
   * What a seat's keyboard lamps show.
   */
  keyLights?: WorldKeyLightSection | null;
  /**
   * Runs of presented frames the host keeps when the world names them.
   */
  highlights?: (WorldHighlightRow | null)[] | null;
  /**
   * The rules that react to the world's state and write it.
   */
  rules?: (WorldRule | null)[] | null;
  /**
   * The authored identity that seeds an owned world's player.
   */
  identity?: WorldIdentityDefinition | null;
  /**
   * Group kinds and the groups and memberships the world starts with.
   */
  groups?: WorldGroupsSection | null;
  /**
   * The vocabulary of property names the world's carriers and interactions may use.
   */
  properties?: WorldPropertyRegistrySection | null;
  /**
   * The property interactions: what happens when one thing with a property meets another.
   */
  interactions?: WorldInteractionsSection | null;
  /**
   * The world seed, one value that rerolls every random draw in the document at once.
   */
  generation?: WorldGenerationDefaults | null;
  /**
   * Named random sources draw sites reference, so several sites can share one table while drawing independent sequences.
   */
  generators?: (GeneratorRow | null)[] | null;
  /**
   * Other worlds this world names, which its portals and destinations resolve against.
   */
  references?: (WorldReference | null)[] | null;
  /**
   * The portals that join this world to the worlds its references name.
   */
  portals?: WorldPortalsSection | null;
  /**
   * The simulation rate: how many fixed steps the authority advances each second.
   */
  simulation?: WorldSimulationDefaults | null;
  /**
   * How an instance of a referenced world is chosen or minted when a player travels to it.
   */
  destinations?: (WorldDestination | null)[] | null;
  /**
   * The keys trusted to admit remote peers; absent, no remote peer is admitted.
   */
  admission?: (WorldAdmissionEntry | null)[] | null;
  /**
   * The neighbouring worlds this one borders, edge by edge, and the overlap the seam between them keeps.
   */
  adjacencies?: (WorldAdjacency | null)[] | null;
  /**
   * The fonts the world's text surfaces can use.
   */
  text?: TextFontCatalogDefinition | null;
  /**
   * Facts about the world for its readers, such as its credited authors.
   */
  metadata?: WorldMetadataSection | null;
  /**
   * The world's self-update settings.
   */
  update?: WorldUpdateDefaults | null;
  /**
   * The music scores the world can play, each pinned by its content hash.
   */
  music?: (WorldMusicRow | null)[] | null;
  /**
   * Per-seat mode families (such as a camera or build mode) a seat switches between.
   */
  seatModes?: (WorldSeatModeFamily | null)[] | null;
  /**
   * Probes that read live hardware or a recorded track at a bounded rate and route their channels into the world.
   */
  probes?: (WorldProbe | null)[] | null;
  /**
   * Captures the world schedules of itself, and the directory they are written to.
   */
  captures?: WorldCapturesSection | null;
  /**
   * Commands submitted at scheduled ticks, and the tick the world writes its state export at.
   */
  schedule?: WorldScheduleSection | null;
  /**
   * Named splines a camera path or a body's curve-follow target follows.
   */
  curves?: (WorldCurveRow | null)[] | null;
  /**
   * The surfaces, free volumes and live media bodies find routes through.
   */
  navigation?: WorldNavigationSection | null;
  /**
   * The pattern-language table rules match over the world's topology.
   */
  patterns?: (PatternRow | null)[] | null;
  /**
   * Static lookup tables rules read by name, each pinned by its content hash.
   */
  tables?: (TableRow | null)[] | null;
  /**
   * Search jobs that ask what a board would be, by trying each token at every other cell under the world's rules.
   */
  search?: WorldSearchSection | null;
  /**
   * The emulated machines the world runs, each named so a screen can show it; absent, no machine runs.
   */
  machines?: (WorldMachine | null)[] | null;
  /**
   * Rule groups that claim rules and run them together, to a fixpoint or in stages; absent, every rule runs on its own.
   */
  ruleGroups?: (RuleGroupDeclaration | null)[] | null;
  /**
   * Named cell sets a rule addresses as one.
   */
  sets?: (CellSetRow | null)[] | null;
  /**
   * What each body's aim meets and where a creation would rest there (WorldAim).
   */
  aims?: (WorldAim | null)[] | null;
  /**
   * What a seat's view draws over the world for its own body (WorldMarks).
   */
  marks?: (WorldMarks | null)[] | null;
  /**
   * The world's named presentation clocks.
   */
  timeline?: WorldTimelineSection | null;
  /**
   * Console commands the world builds from existing verbs.
   */
  commands?: (WorldConsoleCommand | null)[] | null;
  /**
   * Authored input programs, each with the part of the world its replay restores and compares.
   */
  replays?: (WorldScopedReplay | null)[] | null;
  /**
   * The companion roles the world offers; absent, every companion is refused.
   */
  roles?: (WorldRole | null)[] | null;
  /**
   * How a seat's controls are worked to carry its body along a route, the way a player at a pad works them.
   */
  seatPrograms?: (WorldSeatProgram | null)[] | null;
  /**
   * Routes a seat plays through the world, step by step.
   */
  routes?: (WorldRoute | null)[] | null;
  /**
   * Gets or initializes the world's shade programs, each under its computed identity: read, the table a document carried, which resolves the uses that name a program by key; written, every program this definition's uses name (Of), so a row no use names is never written and a use that holds its program carries it. ABSENT when nothing uses a program.
   */
  shades?: {
    [k: string]: SdfShadeDefinitionVariant2 | null;
  } | null;
  /**
   * Gets the stable document id used when this world submits to another document, or null when the document authors none.
   */
  documentId?: string | null;
  /**
   * Gets the surface this document offers a host that imports it (WorldExports): the names the host may read, drive, and bind to. Every other name the document declares is private to it. Consumed where the document is imported (WorldModuleExports), so a live document always carries null here and the validator refuses anything else.
   */
  exports?: WorldExports | null;
  /**
   * Gets the ordered documents this file composes — each a WorldImport naming a file path resolved against this document's own directory and an optional alias its names compose under (see WorldDocumentBasis). Composition applies the defaults imports, the ordinary imports, and this file's own body in that order, each tier refining the one below.
   */
  imports?: (WorldImport | null)[] | null;
  /**
   * Gets the document schema tag — SchemaVersion for a well-formed document.
   */
  schema?: "puck.world.definition.v1";
  [k: string]: unknown;
} | null;

/**
 * An authored effect row a rule fires when its gate holds. The arms declared here are the ones this library owns — every one addresses a state row and nothing else; a document project appends its own derived arms (a participant's kinematics, a presentation cue, a whole-row document upsert) through its own rule vocabulary (RuleVocabulary.ExtendJson) rather than by editing this list.
 */
export type ActionEffect = ActionEffectSetState | ActionEffectAddState | ActionEffectPushState | ActionEffectTransformState | ActionEffectGenerate | ActionEffectRemoveStateCell | ActionEffectScheduleState | ActionEffectTransaction | ActionEffectIf | ActionEffectClaim | ActionEffectRelease | ActionEffectForEachPool | ActionEffectClaimPair | ActionEffectRewindGroup | WorldEffectConsumeInput | WorldEffectSetVerticalVelocity | WorldEffectScaleVerticalVelocity | WorldEffectPlanarImpulse | WorldEffectTimedMove | WorldEffectStrike | WorldEffectStartTimer | WorldEffectDesignate | WorldEffectEmitCue | WorldEffectApplyRigidImpulse | WorldEffectCarryBody | WorldEffectReleaseCarried | WorldEffectPaintField | WorldEffectUpsertHudPanel | WorldEffectRemoveHudPanel | WorldEffectUpsertPlacement | WorldEffectAimPlace | WorldEffectAimRemove | WorldEffectAimMove | WorldEffectEditState | WorldEffectRemovePlacement | WorldEffectSave | WorldEffectPoseCell | WorldEffectPose | WorldEffectSetIdentityFact | WorldEffectClaimIdentityRecord | WorldEffectClaimIdentityPair | WorldEffectSetIdentityRecord | WorldEffectReleaseIdentityRecord | WorldEffectSetBodyState | WorldEffectHoldProducer | WorldEffectReleaseProducer | null;

/**
 * Adds to a named state cell — the same shape as SetState, here the source is the addend rather than the replacement.
 */
export type ActionEffectAddState = {
  $type?: "addState";
  /**
   * The state row name (or the host's counter slot).
   */
  state: StateChannelRefNonNullable;
  /**
   * The literal addend, or null when FromState spells a live addend instead — see Value's remarks.
   */
  value?: number | null;
  /**
   * The addressed participant — see Target.
   */
  target?: ActionTarget;
  /**
   * The cell inside State — see Key.
   */
  key?: StateChannelRefNonNullable;
  /**
   * See FromState's remarks; here the addend is read live rather than the replacement.
   */
  fromState?: StateChannelRefNonNullable;
  /**
   * The cell inside FromState — see FromKey.
   */
  fromKey?: StateChannelRefNonNullable;
  /**
   * See ValueSeconds's remarks; here the converted tick count is the addend rather than the replacement.
   */
  valueSeconds?: number | null;
  /**
   * See Expression.
   */
  expression?: ExpressionProgramNonNullable2;
};

/**
 * Claims one lowest-free instance from a declared pool and fires Effects with Binding bound to that fresh, generation-checked instance. A full pool, an initializer refusal, or any nested effect refusal rejects this effect and rewinds the enclosing firing.
 */
export type ActionEffectClaim = {
  $type?: "claim";
  /**
   * The declared pool to claim from.
   */
  pool: StateChannelRefNonNullable;
  /**
   * The lexical instance name available only inside Effects.
   */
  binding: CellName;
  /**
   * The ordered initializer and body effects run under the fresh binding.
   */
  effects: (ActionEffect | null)[];
};

/**
 * Claims one pair-pool instance for two currently bound endpoint instances, then runs its body under the fresh pair binding. Endpoint handles remain generation-checked, so a released/reclaimed endpoint cannot be paired through a stale alias.
 */
export type ActionEffectClaimPair = {
  $type?: "claimPair";
  /**
   * The declared pair pool.
   */
  pool: StateChannelRefNonNullable;
  /**
   * The lexical binding for the left endpoint.
   */
  left: CellName;
  /**
   * The lexical binding for the right endpoint.
   */
  right: CellName;
  /**
   * The lexical binding for the fresh pair instance.
   */
  binding: CellName;
  /**
   * The ordered body under Binding.
   */
  effects: (ActionEffect | null)[];
};

/**
 * Snapshots one pool's live generation-checked instances and fires Effects for each under Binding. A release or reclaim inside the body cannot make a replacement slot appear in the same sweep.
 */
export type ActionEffectForEachPool = {
  $type?: "forEachPool";
  /**
   * The declared pool to visit.
   */
  pool: StateChannelRefNonNullable;
  /**
   * The lexical binding available only inside Effects.
   */
  binding: CellName;
  /**
   * The ordered effects run for each snapshot instance.
   */
  effects: (ActionEffect | null)[];
};

/**
 * Redraws a draw site (a state row declaring a Draw). A draw's moment is authored through the rule that fires this: a TickPeriod site redraws on an ordinary $tick-scheduled rule and a Event site on an event-gated one, so timing costs no mutation ordinal.
 */
export type ActionEffectGenerate = {
  $type?: "generate";
  /**
   * The draw site's row name. One name, not a (source, destination) pair: a site's source is its own facet and a site is a scalar slot, so there is nothing else to address.
   */
  row: StateChannelRefNonNullable;
};

/**
 * Branches on a predicate: fires Then when it holds, else Else when present. Both branches read the frame at the effect's own position, so an earlier effect's same-firing write is visible to the condition exactly as it is to a later effect's own operand. A condition that fails to evaluate (an arithmetic fault, a missing table key) runs neither branch and is reported the same way a failing top-level effect is; a false condition with no branch that fires is not a failure. An effect inside a branch that itself refuses is refused on the same terms as a top-level effect — a branch is not a transaction, though a Transaction may appear inside one when this if is not itself inside a transaction.
 */
export type ActionEffectIf = {
  $type?: "if";
  /**
   * The gate.
   */
  condition: ActionPredicateNonNullable;
  /**
   * The branch fired when Condition holds.
   */
  then: (ActionEffect | null)[];
  /**
   * The branch fired when it does not, or null to fire nothing.
   */
  else?: (ActionEffect | null)[] | null;
};

export type ActionEffectList = (ActionEffect | null)[];

/**
 * Pushes one numeric value into a history row's ring (see Ring), the same source spellings as SetState minus text: exactly one of Value, FromState, or Expression.
 */
export type ActionEffectPushState = {
  $type?: "pushState";
  /**
   * The history row.
   */
  state: StateChannelRefNonNullable;
  /**
   * An exact decimal literal in the row's kind.
   */
  value?: number | null;
  /**
   * A state row or reserved channel read live at every firing.
   */
  fromState?: StateChannelRefNonNullable;
  /**
   * The cell of FromState, or null for its slot.
   */
  fromKey?: StateChannelRefNonNullable;
  /**
   * A bounded numeric expression evaluated in the row's kind.
   */
  expression?: ExpressionProgramNonNullable2;
};

/**
 * Releases the currently bound pool instance named by Binding. A stale or already released binding refuses the enclosing firing instead of selecting a later reclaim of the same slot.
 */
export type ActionEffectRelease = {
  $type?: "release";
  /**
   * The lexical instance binding to release.
   */
  binding: CellName;
};

/**
 * Removes one addressed cell from a declared state row.
 */
export type ActionEffectRemoveStateCell = {
  $type?: "removeStateCell";
  /**
   * The row to remove from.
   */
  state: StateChannelRefNonNullable;
  /**
   * The optional cell key.
   */
  key?: StateChannelRefNonNullable;
};

/**
 * Restores and removes the newest retained turn of a named undo group.
 */
export type ActionEffectRewindGroup = {
  $type?: "rewindGroup";
  /**
   * The undo-enabled rule group.
   */
  group: CellName;
};

/**
 * Writes an absolute simulation due tick into an integer state cell. The delay is converted against the document's authored simulation rate and rounded up, so it never fires early. A companion rule compares $tick against the cell and removes it after handling, forming a bounded, document-backed scheduler.
 */
export type ActionEffectScheduleState = {
  $type?: "scheduleState";
  /**
   * The integer destination row.
   */
  state: StateChannelRefNonNullable;
  /**
   * The non-negative delay, rounded up to simulation ticks.
   */
  delaySeconds: number;
  /**
   * The optional cell key.
   */
  key?: StateChannelRefNonNullable;
};

/**
 * Writes a named state cell — a state-section row's cell at rule scope, a counter slot inside a host's per-participant action program.
 */
export type ActionEffectSetState = {
  $type?: "setState";
  /**
   * The state row name (or the host's counter slot).
   */
  state: StateChannelRefNonNullable;
  /**
   * The literal value to write, or null when FromState spells a live operand to copy instead — exactly one of the source spellings is authored (refused by name when both or neither are present, the same duality CompareState's own comparand carries).
   */
  value?: number | null;
  /**
   * The addressed participant — meaningful only inside a host's per-participant program; a non-Self target is refused at rule scope, where there is no participant to select.
   */
  target?: ActionTarget;
  /**
   * The cell inside State — null writes the row's slot cell, which a keyed row does not have (refused by name).
   */
  key?: StateChannelRefNonNullable;
  /**
   * Another declared state-section row name, or a reserved channel, read live at fire time and copied in place of an authored Value — the row that resets to another row's own current value (a shadow row mirroring a counter someone else advances), never only a standing literal. Resolved through the same operand walk CompareState's own ComparandState uses; mixing a fixed row into an int destination (or the reverse) is refused by name rather than coerced.
   */
  fromState?: StateChannelRefNonNullable;
  /**
   * The cell inside FromState, on the same (row, key) terms as Key. Refused when FromState names a reserved channel or is absent.
   */
  fromKey?: StateChannelRefNonNullable;
  /**
   * An alternative to Value for a kind=Int state row: writes the row's raw engine-tick representation of a duration rather than the duration's own numeric value. Authored in seconds — a physical unit, not a tick count, so a document's rate can change without silently retuning the written duration — and converted once at rule compile time to an exact whole engine-tick count via TryDurationEngineTicksExact, never re-derived at runtime and never rounded: a duration that is not an exact whole engine-tick count is refused rather than silently rounded away (DurationNotExactEngineTicks). Typed Decimal rather than float because JSON deserializes a number token to Decimal exactly (base-10, no binary-float intermediate), and most terminating decimals — the only ones an author can spell — have no exact binary float or fixed-point spelling either.
   */
  valueSeconds?: number | null;
  /**
   * The literal a kind=Text state row's cell takes — the fourth spelling beside Value/FromState/ValueSeconds, exactly one authored. Every state-bound document value re-resolves on the write, so this is how a rule restyles what a state-bound document row names.
   */
  text?: string | null;
  /**
   * A bounded numeric expression evaluated in the destination row's integer or fixed-point domain. Exactly one source spelling is authored.
   */
  expression?: ExpressionProgramNonNullable2;
  /**
   * The base64url-encoded vector literal a vector state row's cell takes.
   */
  vector?: string | null;
};

/**
 * Applies effects in order within a savepoint. On refusal the savepoint rewinds and OnFailure runs. The compiler requires a non-empty main branch and forbids nested transactions, including through an If branch.
 */
export type ActionEffectTransaction = {
  $type?: "transaction";
  /**
   * The main transaction branch.
   */
  effects: (ActionEffect | null)[];
  /**
   * The optional branch run after a main-branch refusal.
   */
  onFailure?: (ActionEffect | null)[] | null;
};

/**
 * Applies a bounded state transform through the ordinary mutation pipeline.
 */
export type ActionEffectTransformState = {
  $type?: "transformState";
  /**
   * The typed operation.
   */
  transform: StateTransform;
};

export type ActionFact = "Grounded" | "Airborne" | "Rising" | "Falling" | "AffectedBy" | "InMedium" | "AtMediumBand" | "HoldingUnwalkable" | "Unsupported" | "Resting" | "Weightless" | "Carrying" | "Carried";

export type ActionFactNullable = "Grounded" | "Airborne" | "Rising" | "Falling" | "AffectedBy" | "InMedium" | "AtMediumBand" | "HoldingUnwalkable" | "Unsupported" | "Resting" | "Weightless" | "Carrying" | "Carried";

export type ActionFactTrigger = {
  /**
   * The body fact.
   */
  fact: ActionFact;
  /**
   * The effects applied in order.
   */
  effects: (ActionEffect | null)[];
  /**
   * The predicate that must hold, or null for always.
   */
  gate?: ActionPredicateNullable2 | null;
  /**
   * Level or edge.
   */
  mode?: ActionTriggerMode;
};

/**
 * A data-composable gate over named state. A rule fires only while its gate holds. The $type string is the JSON discriminator, the same convention every polymorphic row family uses; the arms declared here are the ones this library owns, and a document project appends its own derived arms through its own rule vocabulary (RuleVocabulary.ExtendJson) rather than by editing this list.
 */
export type ActionPredicate = ActionPredicateCompareState | ActionPredicateCompareValue | ActionPredicateAll | ActionPredicateAnyNonNullable | ActionPredicateNot | WorldPredicateNow | WorldPredicateRecently | WorldPredicateTimerElapsed | WorldPredicateHeld | null;

/**
 * Every inner predicate holds (conjunction).
 */
export type ActionPredicateAll = {
  $type?: "all";
  predicates: ActionPredicateListNonNullable;
};

/**
 * At least one inner predicate holds (disjunction). The list must be non-empty.
 */
export type ActionPredicateAny = {
  $type?: "any";
  /**
   * The non-empty child-predicate list.
   */
  predicates: ActionPredicateList;
};

/**
 * At least one inner predicate holds (disjunction). The list must be non-empty.
 */
export type ActionPredicateAnyNonNullable = {
  $type?: "any";
  predicates: ActionPredicateList;
};

/**
 * Compares a named state cell against either a fixed authored value, or another named state cell/reserved channel read live at the same evaluation. Exactly one of Value, Text and ComparandState must be present. The comparand-row spelling is what lets a gate track a moving threshold — $tick compared against a schedule row the rule's own effects advance is "every N ticks"; a round row compared against a declared length row is a round boundary — composition over the same two-sided comparison, never a new mechanism.
 */
export type ActionPredicateCompareState = {
  $type?: "compareState";
  /**
   * A declared state-section row name, or one of the reserved channels the compiler's vocabulary answers (RuleFacts and whatever a document project registers). Inside a host's per-participant action program, a named counter slot the program declares.
   */
  state: StateChannelRefNonNullable;
  /**
   * The comparison to apply.
   */
  comparison: ExpressionComparisonNonNullable;
  /**
   * The authored constant comparand, or null when ComparandState or Text spells the comparand instead.
   */
  value?: number | null;
  /**
   * The cell inside State to read — null reads the row's slot cell, which a keyed row does not have (refused by name rather than silently reading cells[0]).
   */
  key?: StateChannelRefNonNullable;
  /**
   * Another declared state-section row name, or a reserved channel, read live and compared instead of Value. A dotted spelling (an author reaching for row.key in one string) is refused by name — address the cell with ComparandKey instead. Comparing across incompatible cell kinds (an int row against a fixed row, say) is refused by name — mixing scales silently is worse than naming the mismatch.
   */
  comparandState?: StateChannelRefNonNullable;
  /**
   * The cell inside ComparandState, on the same (row, key) terms as Key. Refused when ComparandState names a reserved channel or is absent.
   */
  comparandKey?: StateChannelRefNonNullable;
  /**
   * A literal Text comparand instead of Value or ComparandState. Text supports ordinal equality and inequality; numeric and text kinds never compare implicitly.
   */
  text?: string | null;
};

/**
 * Comparison of two bounded numeric expressions. Arithmetic failure makes this comparison false.
 */
export type ActionPredicateCompareValue = {
  $type?: "compareValue";
  /**
   * Left numeric expression.
   */
  left: ExpressionProgramNonNullable2;
  /**
   * The comparison operation.
   */
  comparison: ExpressionComparisonNonNullable;
  /**
   * Right numeric expression.
   */
  right: ExpressionProgramNonNullable2;
  /**
   * The common Int or Fixed domain, or null to infer it the way a local's is: Int, unless both sides are constants alone and one holds a fraction, and the other domain when the first does not compile. No implicit conversion is performed between the sides.
   */
  kind?: CellKind | null;
};

export type ActionPredicateList = (ActionPredicateNullable | null)[];

export type ActionPredicateListNonNullable = (ActionPredicateNullable | null)[];

/**
 * A data-composable gate over named state. A rule fires only while its gate holds. The $type string is the JSON discriminator, the same convention every polymorphic row family uses; the arms declared here are the ones this library owns, and a document project appends its own derived arms through its own rule vocabulary (RuleVocabulary.ExtendJson) rather than by editing this list.
 */
export type ActionPredicateNonNullable = ActionPredicateCompareState | ActionPredicateCompareValue | ActionPredicateAll | ActionPredicateAny | ActionPredicateNot | WorldPredicateNow | WorldPredicateRecently | WorldPredicateTimerElapsed | WorldPredicateHeld | null;

/**
 * Inverts one predicate.
 */
export type ActionPredicateNot = {
  $type?: "not";
  predicate: ActionPredicate;
};

/**
 * Inverts one predicate.
 */
export type ActionPredicateNotNonNullable = {
  $type?: "not";
  /**
   * The child predicate to invert.
   */
  predicate: ActionPredicate;
};

/**
 * A data-composable gate over named state. A rule fires only while its gate holds. The $type string is the JSON discriminator, the same convention every polymorphic row family uses; the arms declared here are the ones this library owns, and a document project appends its own derived arms through its own rule vocabulary (RuleVocabulary.ExtendJson) rather than by editing this list.
 */
export type ActionPredicateNullable = ActionPredicateCompareState | ActionPredicateCompareValue | ActionPredicateAll | ActionPredicateAny | ActionPredicateNotNonNullable | WorldPredicateNow | WorldPredicateRecently | WorldPredicateTimerElapsed | WorldPredicateHeld | null;

/**
 * A data-composable gate over named state. A rule fires only while its gate holds. The $type string is the JSON discriminator, the same convention every polymorphic row family uses; the arms declared here are the ones this library owns, and a document project appends its own derived arms through its own rule vocabulary (RuleVocabulary.ExtendJson) rather than by editing this list.
 */
export type ActionPredicateNullable2 = ActionPredicateCompareState | ActionPredicateCompareValue | ActionPredicateAll | ActionPredicateAny | ActionPredicateNot | WorldPredicateNow | WorldPredicateRecently | WorldPredicateTimerElapsed | WorldPredicateHeld | null;

export type ActionSpec = {
  /**
   * What a press may be, in the order the alternatives outrank one another: while a press is armed, the first trigger still inside its own latch whose gate holds fires and consumes the press, so a press fires at most one of them (a jump that is a wall jump on a face and a ground jump otherwise lists the wall jump first). Each trigger's latch runs from the press, so alternatives may wait different lengths.
   */
  onPress?: (ActionTrigger | null)[] | null;
  /**
   * The release trigger.
   */
  onRelease?: ActionTrigger | null;
  /**
   * The fact-edge triggers.
   */
  onFact?: (ActionFactTrigger | null)[] | null;
};

/**
 * The authored values a slot admits in this world: a player-writable durable slot's input, a rule's or a kit's write, and a value carried in from another world all settle through it.
 */
export type ActionStateEnvelope = ActionStateEnvelopeRange | ActionStateEnvelopeSet | null;

/**
 * An inclusive numeric interval.
 */
export type ActionStateEnvelopeRange = {
  $type?: "range";
  /**
   * The least admitted value.
   */
  minimum: number;
  /**
   * The greatest admitted value.
   */
  maximum: number;
};

/**
 * A closed numeric set. Values are authored labels encoded in the slot's deterministic numeric domain.
 */
export type ActionStateEnvelopeSet = {
  $type?: "set";
  /**
   * The admitted values.
   */
  values: number[];
};

export type ActionStateKind = "Counter" | "Timer";

/**
 * Declares one named body-state slot shared by every kit action in the world. The carrying WorldStateSection lane selects whether it belongs to the body or its identity.
 */
export type ActionStateSlot = {
  /**
   * The stable slot name predicates and effects reference.
   */
  name: string;
  /**
   * Whether the slot stores a counter or a remaining timer.
   */
  kind: ActionStateKind;
  /**
   * The initial counter value or timer duration in seconds.
   */
  initial?: number;
  /**
   * An optional body fact that resets the slot to Initial while it holds.
   */
  resetFact?: ActionFactNullable | null;
  /**
   * Whether the identity driving the body may submit a value for the slot.
   */
  playerWritable?: boolean;
  /**
   * The visited world's admitted effective values. Required for a player-writable slot.
   */
  envelope?: ActionStateEnvelope | null;
};

/**
 * The participant an action effect addresses. A document-scope rule has no participant to select, so only Self is admitted there; the other members belong to a host's per-participant action programs, which share the SetState/AddState shapes with the rule compiler and therefore carry the member on the wire.
 */
export type ActionTarget = "Self" | "ProducerTarget" | "AffectingSubject";

/**
 * One trigger of a kit's action program: the effects that fire, the gate that must hold, and the latch that keeps a press armed while the gate is closed.
 */
export type ActionTrigger = {
  /**
   * The effects applied in order.
   */
  effects: ActionEffectList;
  /**
   * The predicate that must hold, or null for always.
   */
  gate?: ActionPredicateNullable2 | null;
  /**
   * How long a press stays armed waiting for the gate (the jump buffer).
   */
  latchSeconds?: number;
};

/**
 * One edge/latch vocabulary, shared by every gated trigger the engine evaluates — a per-body fact trigger and a state rule alike. It is deliberately not two concepts with two spellings: "fires while the condition holds" and "fires once when the condition becomes true" is the same distinction at both scopes, so it is the same enum.
 */
export type ActionTriggerMode = "Level" | "Edge";

/**
 * Specializes a finite solve to a minimum-cost assignment: every variable takes a distinct target, and the total of their additive integer costs is minimal.
 */
export type AssignmentModel = {
  /**
   * One target-cost vector per variable.
   */
  costs: (Int32List | null)[];
  /**
   * The scalar integer mask of currently open targets.
   */
  openTargets: StateChannelRefNonNullable;
  /**
   * An optional rule-owned text slot for the authoritative matching certificate.
   */
  checkpoint?: StateChannelRefNonNullable;
  /**
   * Check the chosen slots for legality without changing them.
   */
  checkOnly?: boolean;
  /**
   * An optional integer slot recording successful solver work, excluding verification.
   */
  work?: StateChannelRefNonNullable;
  /**
   * An optional integer slot receiving the minimum total cost of a successful solve.
   */
  optimum?: StateChannelRefNonNullable;
  /**
   * An optional integer slot read to step to another equally good assignment: the solver's answer is turned that many times along a cycle or path of edges its certificate proves tight, turn k the first such change from source k (modulo the source count) onward, in source and target order. Turns are a deterministic sequence, not a ranking, and can come back round; 0 (the default) is the solver's own answer, and an answer with no equal is unchanged by any number. The turns share the solve's budget.
   */
  variant?: StateChannelRefNonNullable;
  /**
   * An optional integer slot receiving 1 when another assignment reaches the same least cost and 0 when the published one is the only one.
   */
  alternatives?: StateChannelRefNonNullable;
};

export type BindableAngle = number | string | ShapeNonNullable5;

export type BindableColor = string | ShapeNonNullable3;

export type BindableDirection = [number, number, number] | ShapeNonNullable;

export type BindableScalar = number | string | ShapeNonNullable5;

export type BindableVector2 = [number, number] | ShapeNonNullable7;

export type BindableVector3 = [number, number, number] | ShapeNonNullable;

export type BindingActivatorDefinition = {
  sequence: (string | null)[];
  mode?: BindingActivatorMode;
  timeoutTicks?: number | null;
};

export type BindingActivatorMode = "Held" | "Tapped";

export type BindingBarEdge = "Bottom" | "Top" | "Left" | "Right";

export type BindingBarPreferences = {
  hideUnbound?: boolean | null;
  scale?: number | null;
  contrastBoost?: number | null;
  uiScale?: number | null;
  layout?: string | null;
  model?: string | null;
};

export type BindingChordDefinition = {
  group: DocumentIdentifier;
  chord?: (string | null)[] | null;
  page?: BindingPageDefinition | null;
  command?: BindingCommandDefinition | null;
  held?: (string | null)[] | null;
};

export type BindingCommandDefinition = {
  command?: string | null;
  channel?: ChannelRef | null;
  scale?: number | null;
  holdRelease?: boolean;
  label?: string | null;
  icon?: string | null;
  value?: CommandValue | null;
  mode?: BindingEntryMode;
  text?: string | null;
  passThrough?: boolean;
};

export type BindingContextDefinition = {
  family: string;
  state: string;
  group: DocumentIdentifier;
};

export type BindingEntryMode = "Hold" | "Toggle";

export type BindingModifierDefinition = {
  id: string;
  sources: (string | null)[];
  pressThreshold?: number;
  releaseThreshold?: number;
  label?: string | null;
  icon?: string | null;
};

export type BindingPageDefinition = {
  id: string;
  entries: BindingPageEntryDefinitionList;
  label?: string | null;
  icon?: string | null;
  inherits?: string | null;
};

export type BindingPageEntryDefinition = {
  sources: (string | null)[] | null;
  command?: string | null;
  channel?: ChannelRef | null;
  scale?: number | null;
  activateOn?: CommandPhase | null;
  label?: string | null;
  id?: string | null;
  value?: CommandValue | null;
  text?: string | null;
  activator?: BindingActivatorDefinition | null;
  mode?: BindingEntryMode;
};

export type BindingPageEntryDefinitionList = (BindingPageEntryDefinition | null)[];

export type BindingProfileDocument = {
  version: string;
  modifiers: (BindingModifierDefinition | null)[];
  chords: (BindingChordDefinition | null)[];
  contexts?: (BindingContextDefinition | null)[] | null;
  wheels?: (BindingWheelDefinition | null)[] | null;
  bindingBar?: BindingBarPreferences | null;
};

export type BindingWheelDefinition = {
  id: string;
  group: DocumentIdentifier;
  holdPages: (string | null)[];
  rings: (BindingPageDefinition | null)[];
  style?: BindingWheelStyleDefinition | null;
  labelRow?: string | null;
  iconRow?: string | null;
};

export type BindingWheelExcursionDefinition = {
  deadZone: number;
  thresholds: number[];
  spatialTravelFraction?: number;
  hysteresis?: number;
};

export type BindingWheelPlacement = "Pointer" | "ViewportCenter";

export type BindingWheelRingSelectionMode = "Explicit" | "Excursion";

export type BindingWheelSpatialSelectionMode = "Disabled" | "Angle" | "HitTarget";

export type BindingWheelStyleDefinition = {
  pointerSelection?: BindingWheelSpatialSelectionMode;
  placement?: BindingWheelPlacement;
  deadZoneFraction?: number;
  ringWidthFraction?: number;
  outerGraceRingFraction?: number;
  sectorOffset?: number;
  initialRing?: number;
  ringSelection?: BindingWheelRingSelectionMode;
  excursion?: BindingWheelExcursionDefinition | null;
  axisDeadZone?: number;
  selectionGraceSeconds?: number;
  switchFraction?: number;
  fadeOutSeconds?: number;
  fadeOutEase?: number;
};

export type BloomQuality = "Off" | "Low" | "High";

/**
 * What BoardCombine writes into its board, cell by cell. A cell is a member of a board when its value is not the board's declared empty.
 */
export type BoardCombineOp = "Copy" | "Fill" | "Clear" | "And" | "Or" | "Xor" | "AndNot" | "Not" | "Shift" | "Image" | "Reach";

export type BodyContactDirection = "Command" | "HeldUp" | "HeldSide";

export type BodyContactSample = "Support" | "Grip";

export type BodyFaceSlots = {
  active: string;
  x: string;
  z: string;
};

export type BodyHoldBond = "Surface" | "Free" | "Medium";

export type BodyHoldForward = "Heading" | "Intent" | "Velocity" | "Surface";

export type BodyHoldKind = "None" | "Gravity" | "Pull" | "Lift";

export type BodyMotionCurve = "Linear" | "Smoothstep";

export type BodyMotionOp = "SenseNearestInCone" | "ProduceSteeringIntent" | "FaceSensorTarget" | "ProduceFlockIntent" | "ResolveYawAttitudeAndPlanarFrame" | "IntegrateLocalAttitude" | "ComputePlanarTargetVelocity" | "ComputeLocalTargetVelocity" | "ShapeVelocity" | "SnapYawToPlanarIntent" | "ResolveDriveFrame" | "ResolveHold" | "RunActionTriggers" | "ApplyHold" | "IntegratePlanarAndVerticalVelocity" | "IntegrateScratchVelocity" | "CommitPose" | "SetVerticalVelocity" | "ScaleVerticalVelocity" | "PlanarImpulse" | "SetState" | "AddState" | "StartTimer" | "Designate" | "Generate" | "TimedMove" | "Strike";

export type BodyMotionProgram = {
  /**
   * The stable name kits use to select the program.
   */
  name: string;
  /**
   * The instruction-set version.
   */
  version: string;
  /**
   * The declared program profile that gates operations and registers.
   */
  kind: BodyProgramKind | null;
  /**
   * The selected domain operations; their phases are intrinsic and cannot be reordered.
   */
  operations: BodyMotionOp[];
  /**
   * The single source supplying the program's target, when it uses target-aware operations.
   */
  target?: BodyTargetSource | null;
  /**
   * The parameters of ComputePlanarTargetVelocity, or null for a target at the full move speed in every direction.
   */
  planarTarget?: BodyPlanarTarget | null;
  /**
   * The body-state counters SnapYawToPlanarIntent faces a world point from while their active counter reads nonzero (a lock-on's target), or null.
   */
  face?: BodyFaceSlots | null;
};

export type BodyPlanarTarget = {
  /**
   * The fraction of the move speed travel across the heading reaches, in [0, 1].
   */
  strafe?: number;
  /**
   * The fraction of the move speed travel against the heading reaches, in [0, 1].
   */
  backward?: number;
};

export type BodyProgramKind = "Motion" | "Producer";

export type BodyProgramParameters = {
  /**
   * Fixed-point scalar arguments keyed by instruction-defined name.
   */
  scalars: {
    [k: string]: number;
  };
  /**
   * Authored channel arguments keyed by instruction-defined name.
   */
  channels: {
    [k: string]: string | null;
  };
  /**
   * Bounded perception and steering arguments for ProduceFlockIntent, absent otherwise.
   */
  flock?: WorldFlockProfile | null;
};

export type BodyTargetFallback = "Hold" | "Roam";

export type BodyTargetScope = "Seats" | "Bodies";

export type BodyTargetSource = BodyTargetSourceSensed | BodyTargetSourceDesignated | BodyTargetSourceCurveFollow | BodyTargetSourceNavigated | null;

export type BodyTargetSourceCurveFollow = {
  $type?: "curve";
  curve: string;
  rate: number;
};

export type BodyTargetSourceDesignated = {
  $type?: "designated";
  register: string;
  fallback?: BodyTargetFallback;
};

export type BodyTargetSourceNavigated = {
  $type?: "navigated";
  domain: string;
  register: string;
  fallback?: BodyTargetFallback;
  profile?: string | null;
};

export type BodyTargetSourceSensed = {
  $type?: "sensed";
  scope: BodyTargetScope;
  range: number;
  halfAngleDegrees: number;
  requiresLineOfSight: boolean;
};

export type CameraBloom = {
  scatter?: number;
  radius?: number;
  cutoff?: number;
};

export type CellKind = "Int" | "Fixed" | "Bool" | "Text" | "Vector";

/**
 * The closed set of cell value kinds a state row declares, shared by every cell the row carries. Carries no float kind: simulation state is float-free by the determinism contract (see Fixed for how a fractional value still rides here). A counter is represented as Fixed; a timer is Int declaring min zero.
 */
export type CellKindNonNullable = "Int" | "Fixed" | "Bool" | "Text" | "Vector";

export type CellName = string;

/**
 * The boolean-closed cell-set vocabulary: the same operators a pattern spells over a word, spelled over the positions of a family, a board, or a zone. Every expression lowers to one CellSet whose width is the carrier's own.
 */
export type CellSetExpression = CellSetExpressionBoard | CellSetExpressionFamily | CellSetExpressionZone | CellSetExpressionEverything | CellSetExpressionNothing | CellSetExpressionAny | CellSetExpressionBothNonNullable | CellSetExpressionComplement | null;

/**
 * The union of the items.
 */
export type CellSetExpressionAny = {
  $type?: "any";
  items: CellSetExpressionListNonNullable;
};

/**
 * The union of the items.
 */
export type CellSetExpressionAnyNonNullable = {
  $type?: "any";
  /**
   * The items.
   */
  items: CellSetExpressionListNonNullable;
};

/**
 * The topology cells of a lattice row whose value falls in an inclusive range.
 */
export type CellSetExpressionBoard = {
  $type?: "board";
  /**
   * The lattice row.
   */
  row: CellName;
  /**
   * The least value a member carries.
   */
  low: number;
  /**
   * The greatest value a member carries.
   */
  high: number;
};

/**
 * The intersection of the items.
 */
export type CellSetExpressionBoth = {
  $type?: "both";
  /**
   * The items.
   */
  items: CellSetExpressionList;
};

/**
 * The intersection of the items.
 */
export type CellSetExpressionBothNonNullable = {
  $type?: "both";
  items: CellSetExpressionList;
};

/**
 * Every position the item does not hold.
 */
export type CellSetExpressionComplement = {
  $type?: "not";
  item: CellSetExpression;
};

/**
 * Every position the item does not hold.
 */
export type CellSetExpressionComplementNonNullable = {
  $type?: "not";
  /**
   * The item.
   */
  item: CellSetExpression;
};

/**
 * Every position of the carrier.
 */
export type CellSetExpressionEverything = {
  $type?: "all";
};

/**
 * The member rows of a family whose slot value falls in an inclusive range.
 */
export type CellSetExpressionFamily = {
  $type?: "family";
  /**
   * The family.
   */
  name: CellName;
  /**
   * The least value a member carries.
   */
  low: number;
  /**
   * The greatest value a member carries.
   */
  high: number;
};

export type CellSetExpressionList = (CellSetExpressionNullable | null)[];

export type CellSetExpressionListNonNullable = (CellSetExpressionNullable | null)[];

/**
 * The boolean-closed cell-set vocabulary: the same operators a pattern spells over a word, spelled over the positions of a family, a board, or a zone. Every expression lowers to one CellSet whose width is the carrier's own.
 */
export type CellSetExpressionNonNullable = CellSetExpressionBoard | CellSetExpressionFamily | CellSetExpressionZone | CellSetExpressionEverything | CellSetExpressionNothing | CellSetExpressionAnyNonNullable | CellSetExpressionBoth | CellSetExpressionComplement | null;

/**
 * No position at all.
 */
export type CellSetExpressionNothing = {
  $type?: "none";
};

/**
 * The boolean-closed cell-set vocabulary: the same operators a pattern spells over a word, spelled over the positions of a family, a board, or a zone. Every expression lowers to one CellSet whose width is the carrier's own.
 */
export type CellSetExpressionNullable = CellSetExpressionBoard | CellSetExpressionFamily | CellSetExpressionZone | CellSetExpressionEverything | CellSetExpressionNothing | CellSetExpressionAny | CellSetExpressionBoth | CellSetExpressionComplementNonNullable | null;

/**
 * The boolean-closed cell-set vocabulary: the same operators a pattern spells over a word, spelled over the positions of a family, a board, or a zone. Every expression lowers to one CellSet whose width is the carrier's own.
 */
export type CellSetExpressionNullable2 = CellSetExpressionBoard | CellSetExpressionFamily | CellSetExpressionZone | CellSetExpressionEverything | CellSetExpressionNothing | CellSetExpressionAnyNonNullable | CellSetExpressionBoth | CellSetExpressionComplementNonNullable | null;

/**
 * The pile positions of an ordered or keyed row whose value falls in an inclusive range.
 */
export type CellSetExpressionZone = {
  $type?: "zone";
  /**
   * The row.
   */
  row: CellName;
  /**
   * The least value a member carries.
   */
  low: number;
  /**
   * The greatest value a member carries.
   */
  high: number;
};

export type CellSetRow = {
  /**
   * The set's stable name — unique within the document.
   */
  name: CellName;
  /**
   * The expression the name stands for.
   */
  set: CellSetExpressionNonNullable;
};

export type CellValue = CellValueJsonConverterIntShape | CellValueJsonConverterFixedShape | CellValueJsonConverterBoolShape | CellValueJsonConverterTextShape | CellValueJsonConverterVectorShape;

export type CellValueJsonConverterBoolKind = "Bool";

/**
 * The schema-only Bool wire arm.
 */
export type CellValueJsonConverterBoolShape = {
  kind: CellValueJsonConverterBoolKind;
  value: boolean;
};

/**
 * The Fixed arm's sole kind token.
 */
export type CellValueJsonConverterFixedKind = "Fixed";

/**
 * The schema-only Fixed wire arm.
 */
export type CellValueJsonConverterFixedShape = {
  kind: CellValueJsonConverterFixedKind;
  value: number;
};

export type CellValueJsonConverterIntKind = "Int";

/**
 * The schema-only Int wire arm.
 */
export type CellValueJsonConverterIntShape = {
  kind: CellValueJsonConverterIntKind;
  value: number;
};

export type CellValueJsonConverterTextKind = "Text";

/**
 * The schema-only Text wire arm.
 */
export type CellValueJsonConverterTextShape = {
  kind: CellValueJsonConverterTextKind;
  value: string;
};

/**
 * The Vector arm's sole kind token.
 */
export type CellValueJsonConverterVectorKind = "Vector";

/**
 * The schema-only Vector wire arm.
 */
export type CellValueJsonConverterVectorShape = {
  kind: CellValueJsonConverterVectorKind;
  value: number[];
};

export type ChainDocument = {
  /**
   * The chain's stable id.
   */
  id: number;
  /**
   * The player-given name (null = unnamed).
   */
  name?: string | null;
  /**
   * The member shape ids, root→tip order.
   */
  shapes: number[];
  /**
   * KindLimb or KindSpine (null = limb when exactly 3 shapes, else spine).
   */
  kind?: string | null;
  /**
   * The live goal position (null = the rest tip — re-seeded at load).
   */
  goal?: DocumentVector3;
  /**
   * The bend-direction hint (null = above the root — re-seeded at load).
   */
  pole?: DocumentVector3;
};

export type ChannelFrame = "World" | "Camera" | "Heading";

export type ChannelRef = unknown;

export type ChannelRole = "MoveAdvance" | "MoveStrafe" | "Turn" | "MoveUp" | "Pitch" | "Roll" | "FaceX" | "FaceY" | "FaceZ" | "MoveX" | "MoveY" | "MoveZ";

export type ChannelShape = "Bipolar" | "Unipolar" | "Binary" | "Relative" | "Text";

export type CommandPhase = "Started" | "Active" | "Completed" | "Canceled";

export type CommandValue = unknown;

/**
 * One amount a Components sums over each component.
 */
export type ComponentSum = {
  /**
   * The keyed Int row of each member's amount, under the member's key; a member with no cell counts zero. Its declared bounds keep a component's sum inside a 64-bit integer at the members row's capacity.
   */
  of: StateChannelRefNonNullable;
  /**
   * The keyed Int row each component's sum is written into, under its label's key.
   */
  into: StateChannelRefNonNullable;
  /**
   * An optional keyed Int row each member's amount is copied into as the projection last summed it, under the member's key, so a rule reading a member's share reads amounts consistent with the totals beside them.
   */
  held?: StateChannelRefNonNullable;
};

export type CreationBehaviorDocument = {
  /**
   * How the creation moves, as a free-text token a consuming world resolves as a kit name: a creation declaring swim inhabits the world's kit row named swim when a placement's inhabit facet omits an explicit kit (a world declaring no such kit rejects the placement loudly, naming every kit it declares). It is not a closed enum — the runtime answer to "how does it move" is the resolved WorldKit.Model, never this string parsed per frame. Null = walk.
   */
  locomotion?: string | null;
  /**
   * The declared screen faces (null = none). A creation with a face shows a feed on its body; the face's default source is pure data, wirable to any camera feed.
   */
  faces?: (CreationFaceDocument | null)[] | null;
  /**
   * The declared sounds (null = none). Omitted from the wire when null, so a creation authored without this member serializes to unchanged bytes.
   */
  sounds?: (CreationSoundDocument | null)[] | null;
  /**
   * Whether a placed copy of the creation may animate at the update-rate lever's reduced tiers (world.rates bodies: at least 30 or 15 updates a second) while it stands small on every view that may see it. Null or false = full rate wherever anything may show or read it; a copy nothing may show holds either way. A body-rooted creation takes the reduced tiers whatever this says.
   */
  reducedRateAtDistance?: boolean | null;
  /**
   * The most often a body wearing the creation re-poses while it rests, in updates a second: while its root and every input its rig reads stand as they stood at its last pose, its idle motion (a breath, a sway) updates at most this often. Null = as often as the motion its parts were measured to make needs (the update-rate lever's tiers, world.rates bodies). A stride or any other input that starts the body moving poses it on that frame whatever this says. Positive; a value of 60 or more is every frame.
   */
  restRate?: number | null;
  /**
   * The presentation bend of a mesh template copy, or null for a rigid copy.
   */
  flowBend?: CreationFlowBendDocument | null;
};

export type CreationCameraDocument = {
  /**
   * The eye's stable id within the creation.
   */
  id: number;
  /**
   * The anchored shape id (a Id). A camera naming a missing shape is dropped at load (its offset frame has no anchor).
   */
  shapeId: number;
  /**
   * The eye offset from the anchored shape's frame origin, in the creation's frame.
   */
  position: DocumentVector3;
  /**
   * The eye heading offset, degrees (null = 0).
   */
  yaw?: number | null;
  /**
   * The eye tilt offset, degrees (null = 0).
   */
  pitch?: number | null;
  /**
   * The vertical field of view, degrees (null = the engine default).
   */
  fov?: number | null;
  /**
   * The look-at target distance ahead (null = 1).
   */
  focus?: number | null;
  /**
   * The named feed this eye publishes (null = the eye's id as a name). A screen face wired to this name shows this eye's live render — pure data, no creature-specific channel.
   */
  feed?: string | null;
};

export type CreationClipDocument = {
  /**
   * The clip's name, unique within the creation.
   */
  name: string;
  /**
   * The driver that plays the clip; its phase is in the units of At.
   */
  driver: string;
  /**
   * The keys, at strictly increasing positions; at least one.
   */
  keys: (CreationClipKeyDocument | null)[];
  /**
   * Whether the clip loops: its position is the driver's phase modulo Period, counted so a negative phase wraps like a positive one, and the stretch from a track's last key back to its first interpolates like any other. Null or false holds: the position is the phase, and a track holds its first key before it and its last key after it. A driver whose phase wraps (a travel or time driver, and a driver that follows one) may play only a looping clip whose period divides the span the phase wraps over.
   */
  wrap?: boolean | null;
  /**
   * A looping clip's period, in phase units (null = one turn, 2π); every key lies in [0, period). Refused on a held clip.
   */
  period?: number | null;
};

export type CreationClipKeyDocument = {
  /**
   * The key's position, in the units of its driver's phase.
   */
  at: number;
  /**
   * The shapes the key poses; a shape the key does not name has no key here, and its track interpolates across this position.
   */
  poses: (CreationClipPoseDocument | null)[];
  /**
   * How the stretch arriving at this key moves: EaseLinear (null), EaseSmooth or EaseHold.
   */
  ease?: string | null;
};

export type CreationClipPoseDocument = {
  /**
   * The name of the shape posed. A shape carrying domain folds may not be posed.
   */
  shape: string;
  /**
   * The turn's steps, composed in the order written, the first turning first; the composed turn is under a half turn. Null is no turn.
   */
  turn?: (CreationClipTurnDocument | null)[] | null;
  /**
   * The translation, in creation units, added after every turn of the shape. Null is none.
   */
  slide?: [number, number, number];
};

export type CreationClipTurnDocument = {
  /**
   * The axis, non-zero; its length is ignored.
   */
  axis: [number, number, number];
  /**
   * The angle in radians, right-handed about Axis.
   */
  angle: number;
};

export type CreationColorDocument = {
  /**
   * The name a colour field writes as @<name>: letters, digits, - and _.
   */
  name: string;
  /**
   * The colour: #RRGGBB or a state.<row>[.<key>] binding.
   */
  color: string;
};

export type CreationContact = "Drawn" | "Shapes";

export type CreationDocument = {
  /**
   * The document version tag (puck.creation.v2).
   */
  schema?: string | null;
  /**
   * The creation's handle, authored literally or through a containing world's Text state cell; normalization narrows a literal value to letters, digits, dashes, and underscores.
   */
  name?: DocumentIdentifier;
  /**
   * The material palette (null = the default sweep).
   */
  palette?: (PaletteEntryDocument | null)[] | null;
  /**
   * The authored shapes (null = empty).
   */
  shapes?: (ShapeDocument | null)[] | null;
  /**
   * The animation timeline frames (null = none).
   */
  frames?: (FrameDocument | null)[] | null;
  /**
   * The IK rig's chains (null = none). Shapes stay flat; a chain only references shape ids.
   */
  chains?: (ChainDocument | null)[] | null;
  /**
   * The creation's anchored camera eyes (null = none). Each rides a shape and produces a named feed — the lantern-fish's lure lens is one entry here.
   */
  cameras?: (CreationCameraDocument | null)[] | null;
  /**
   * The behavior manifest (null = the defaults: walks, no face). Records how the creation moves and any screen faces it declares, so consumers stop re-supplying those facts by hand.
   */
  behavior?: CreationBehaviorDocument | null;
  /**
   * The engraved/embossed text runs the creation carries (null/empty = none). Each is a string laid onto a surface, expanded at emission into Glyph shapes — see TextRunDocument. Omitted from the wire when null, so a creation authored without this member serializes to unchanged bytes.
   */
  textRuns?: (TextRunDocument | null)[] | null;
  /**
   * The authored part identities this creation publishes when used as an entity look (null = none). Each maps a stable identifier to one shape's dynamic transform.
   */
  parts?: (CreationPartDocument | null)[] | null;
  /**
   * The creation-level noise-relief facet (null = none) — see CreationNoiseDocument. Omitted from the wire when null, so a creation authored without it serializes to unchanged bytes.
   */
  noise?: CreationNoiseDocument | null;
  /**
   * The named animation drivers (null = none), any number — see CreationDriverDocument. A shape's Swings/Slides name one of these. Presentation-only, like the facets that read them.
   */
  drivers?: (CreationDriverDocument | null)[] | null;
  /**
   * The inverse-kinematics effectors (null = none), any number — see CreationEffectorDocument. Each corrects a chain of this creation's own shapes so its tip reaches a target, composing after the drivers and the parent chain. Presentation-only, like the drivers.
   */
  effectors?: (CreationEffectorDocument | null)[] | null;
  /**
   * The bounded participating volumes (null = none), any number — see VolumeDocument. Every placement's and body's are candidates for one frame's volume table, which holds the MaxVolumes live ones the views see nearest. Each rides the creation root's or a named shape's dynamic slot; a static placement bakes its frame in. Presentation-only: no distance field, no collider.
   */
  volumes?: (VolumeDocument | null)[] | null;
  /**
   * Optional numeric state binding (state.row[.key]) whose authority value, clamped to [0, 1], uniformly scales the creation about its origin. Zero hides it and removes contact. A solid draws the exact size contact sampled before body motion, published with that tick's snapshot; presentation easing never drives contact.
   */
  sizeBy?: string | null;
  /**
   * The pose clips (null = none), each key poses on joints played by one of Drivers — see CreationClipDocument. Presentation-only, like the drivers.
   */
  clips?: (CreationClipDocument | null)[] | null;
  /**
   * What a solid placement of this creation collides as (null = Drawn); see CreationContact.
   */
  contact?: CreationContact | null;
  /**
   * The point, in the creation's own units, SizeBy scales about (null = the origin): a creation sized by state keeps this point where it stands, so an exhibit resting on a stand can grow and shrink about its own centre. A literal point; drawn and contact alike.
   */
  sizeAbout?: DocumentVector3;
  /**
   * What this creation does to the palette slots of the creation it attaches to (null = nothing): each entry defines a slot its base leaves open or adds paints to one (see PaletteAttachDocument). Only an attachment carries it (CreationAttachments); an attachment carries no palette of its own, since its shapes name its base's slots.
   */
  paletteAttach?: (PaletteAttachDocument | null)[] | null;
  /**
   * The creation's named colours (null = none), each a name and a colour (see CreationColorDocument). A palette colour, fill, bleed, glass scatter, surface, radial stop, paint colour or paint tone written @<name> takes the named colour when the creation is normalized (CreationColors). An attachment's colours replace its base's colours of the same names, so an attachment that carries only colours recolours every surface and paint naming them.
   */
  colors?: (CreationColorDocument | null)[] | null;
  /**
   * The finest spacing, in metres at the creation's drawn size, its bake contours a small feature at (null = DefaultFinestDetail): a rounding, a thin plate or a small round shape asks for a spacing its size implies, and bakes no finer than this. A palm-sized creation seen at palm scale authors a finer one so its rivets and stalks contour round; a view too far to resolve the spacing never bakes it. Between MinFinestDetail and MaxFinestDetail.
   */
  finestDetail?: number | null;
  [k: string]: unknown;
};

/**
 * A curve of an earlier driver's phase, the way a driver's CadenceBy and WeightBy read one signal through another: the value is the height (Z) of the containing world's curves row where its X equals Driver's phase, held at the end knots outside the row's span. The named driver's cadence scales its signal onto the curve's X, and its dynamics smooths it.
 */
export type CreationDriverCurveDocument = {
  /**
   * A driver declared before the one this curve modulates.
   */
  driver: string;
  /**
   * The world's curves row: open and drawn left to right, each knot further along X than the last with its tangent pointing toward +X. The world validator refuses a row that is not.
   */
  curve: string;
};

export type CreationDriverDocument = {
  /**
   * The driver's name, unique within the creation — the spelling a facet's driver member resolves against.
   */
  name: string;
  /**
   * One of SignalPlanarTravel, SignalTravel, SignalTime, SignalSpeed, SignalVerticalSpeed, SignalTurnRate, SignalTravelDirection, SignalLateralAcceleration, SignalForwardAcceleration, a state cell (state.<row>[.<key>], whose numeric value at the frame's tick is the phase times the cadence), or a SignalDriverPrefix earlier driver. The first three integrate: φ accumulates Cadence × the signal's per-frame delta while w > 0, and wraps modulo 2π so a wheel spins forever without losing precision. The rest are instantaneous: φ is set to Cadence × the current value (through Dynamics when one is named), so a facet reading them tracks rather than cycles.
   */
  signal: string;
  /**
   * The signal-to-phase gain: radians per metre for the travel signals, radians per second for SignalTime, radians per metre-per-second for SignalSpeed/SignalVerticalSpeed, radians per radian-per-second for SignalTurnRate, radians per radian for SignalTravelDirection, and radians per metre-per-second-squared for the acceleration signals. Magnitude at most MaxCadence.
   */
  cadence: DocumentScalar;
  /**
   * The gate: every token must hold for the driver's weight to ease toward 1 (it eases toward 0 otherwise, using the authored blend times or WeightSeconds by default, so a limb returns to rest instead of freezing mid-stride). Authored as one token or an array of them — a bare string reads as a one-token gate and canonicalizes to the array form. A token is a Puck.Physics.Motion.BodyFacts member name, WhenAlways, TokenMoving, or TokenStill; null is ungated. At most MaxGateTokens. A token no consumer can resolve gates the driver permanently off.
   */
  when?: (string | null)[] | null;
  /**
   * The exponential time constant in seconds the weight rises over (the gate opening, or a WeightBy level climbing); null uses WeightSeconds. Finite and non-negative; zero applies immediately on the next positive frame delta.
   */
  blendInSeconds?: number | null;
  /**
   * The exponential time constant in seconds the weight falls over (the gate releasing, or a WeightBy level dropping), on the same terms as BlendInSeconds. Independent release timing lets a mechanism settle after a quick body response.
   */
  blendOutSeconds?: number | null;
  /**
   * The containing world's dynamics row (natural frequency, damping, initial response) an instantaneous signal's phase follows through, or null to track the signal exactly. A hip that trails a turn and overshoots as it settles, a lean that builds and relaxes, and a pose that eases toward a new level are one signal read through a second-order response. Refused on an integrating signal and on a SignalDriverPrefix signal, whose phase is a running cycle rather than a level; the world validator refuses a name its dynamics section does not declare.
   */
  dynamics?: string | null;
  /**
   * Scales Cadence each frame by the product of one or more curves, each of an earlier driver's phase, or null to keep it fixed; authored as one curve or an array of them, as WeightBy is. A stride on planar travel that takes its radians per metre from a curve of the body's speed lengthens its stride as the body speeds up, so its step rate rises less than its speed does; a second curve of the travel direction shortens it for a sidestep.
   */
  cadenceBy?: (CreationDriverCurveDocument | null)[] | null;
  /**
   * Sets the level the weight eases toward while the gate holds: the product of one or more curves, each of an earlier driver's phase and clamped to [0, 1], or null for 1. Authored as one curve or an array of them; a single curve canonicalizes to the array form. Two drivers reading one stride's phase through SignalDriverPrefix, one weighted by a falling curve of speed and one by a rising one, cross-fade a walk into a run without their legs ever leaving step; a second curve of the travel direction blends a forward stride with a sidestep and a backpedal the same way, so a cycle authored for each direction plays where the body travels.
   */
  weightBy?: (CreationDriverCurveDocument | null)[] | null;
  /**
   * The driver's mask: ids of the creation's parts (CreationPartDocument). The driver's swings, slides and clip poses play only on shapes those parts cover, and a replacing driver reduces earlier drivers only there. Null is the shapes the driver itself poses.
   */
  parts?: (string | null)[] | null;
  /**
   * How the driver layers: ModeAdd (null) adds its motion to the drivers before it; ModeReplace also scales every driver declared before it by one minus its weight on the shapes its mask covers, so a stance takes the arms from the gait without the gait knowing (Share).
   */
  mode?: string | null;
  /**
   * The name of a world input channel a state-cell signal may be guessed from (null = none). On a client that presents for exactly one seat, which controls the body, while one of that seat's own edges on the channel has been taken in by a tick and its answer has not yet been presented, and for no longer than LeadSeconds, the phase follows the seat's own level on the channel in place of the cell. It changes only that seat's picture, never what the authority computes. The channel must be a button or an axis.
   */
  lead?: string | null;
  /**
   * How long, in seconds, an unanswered guess may show (null = DefaultLeadSeconds). Finite and positive; meaningful only with Lead.
   */
  leadSeconds?: number | null;
  /**
   * The largest magnitude an instantaneous signal reads, in the signal's own units, before its cadence and Dynamics (null = unlimited): a hip that trails an ordinary turn but must not wind itself round a pivot reads its turn rate through a limit, as a body's own reach bounds how far it leans. Finite and positive; refused on an integrating signal and on a SignalDriverPrefix signal.
   */
  limit?: number | null;
  /**
   * The signal's values [from, to] that read as zero and one, before its cadence (null = the signal as it is): the reading is (signal − from) / (to − from), after Limit, held at zero and one beyond them. A move's countdown, state.bodyState.<timer> read over [its seconds, 0], reads the share of the move gone, so a progress layer plays from the move's start to its end at whatever moment a frame presents. Two finite, different numbers, literal; refused on an integrating signal and on a SignalDriverPrefix signal.
   */
  range?: DocumentVector2;
};

export type CreationEffectorDocument = {
  /**
   * The effector's name, unique within the creation — what a read-back or a refusal spells.
   */
  name: string;
  /**
   * The bones, root→tip, each the Name of a shape that DESCENDS from the one before it through Parent. A bone's joint is the pivot of its first Swings entry, or its authored Joint when it swings nothing. Two bones (MinChainBones) solve analytically; three or more — a tail, a tentacle, a spider leg with a coxa — solve by cyclic coordinate descent over Iterations sweeps. At most MaxChainBones.
   */
  chain: (string | null)[];
  /**
   * The Name of the shape whose posed origin IS the end effector — the last bone itself, or a shape descending from it (a boot under a shin, a claw under a tarsus).
   */
  tip: string;
  /**
   * Where the tip is asked to be.
   */
  target: CreationEffectorTargetDocument;
  /**
   * The gate, in the same vocabulary and with the same easing a driver's When uses: the correction blends in while every token holds and back out otherwise, so a released effector returns the limb to its driver-posed pose instead of dropping it.
   */
  when?: (string | null)[] | null;
  /**
   * A constant ceiling on the correction, in [0, 1] (null = 1 — full correction). Multiplied by the eased weight and the layer share, so a half-weight effector suggests rather than commands.
   */
  weight?: DocumentScalar;
  /**
   * The contact latch (null = none) — see CreationPlantDocument.
   */
  plant?: CreationPlantDocument | null;
  /**
   * How much of the tip's tilt the contact takes out, in [0, 1] (null = 0: the tip keeps whatever orientation the solved chain hands it). At 1 the tip's rest orientation is re-aligned to the contact normal: the tip axis that points against the target's probe Direction at rest (creation up for a target that names none) turns onto the surface normal at the target, latched with the plant, or onto world up when the target reports no surface. The turn is the shortest one, about the tip's own origin, so the tip stays on its target and keeps the heading the chain gave it. It is weighted by the eased weight the goal blends by, so a tip a plant releases to its swing (SwingWeight 0) keeps its authored swing off the ground. A boot whose sole is flat at rest keeps it flat when the chain bends to reach a target off its rest offset, and a Standoff equal to the tip origin's rest height then puts the whole sole on the surface.
   */
  align?: number | null;
  /**
   * The level the effector's weight eases toward while its gate holds, from a curve of a driver's phase clamped to [0, 1], read as a driver's WeightBy reads one (null = 1). The driver it names owns the effector: the effector's layer share is that driver's share over every shape the effector writes (EffectorShare), and a driver with no Parts covers what its effectors write. Any declared driver may own one, since every driver advances before any effector solves.
   */
  weightBy?: CreationDriverCurveDocument | null;
  /**
   * The exponential time constant the weight rises over, as a driver's (null = WeightSeconds; zero is immediate).
   */
  blendInSeconds?: number | null;
  /**
   * The exponential time constant the weight falls over, on the same terms.
   */
  blendOutSeconds?: number | null;
};

export type CreationEffectorTargetDocument = {
  /**
   * One of KindSurface, KindBody, KindState or KindShape.
   */
  kind: string;
  /**
   * KindSurface: the probe direction in the creation's frame, so it turns with the body — [0, -1, 0] is "below the body", which on a wall-held body points at the wall's own down. KindShape (optional): the way the tip approaches the point, carried by Shape's motion; its reverse is the normal an effector's align turns the tip onto. Normalized at canonicalization; zero names no direction and is refused.
   */
  direction?: DocumentVector3;
  /**
   * KindSurface: how far along Direction the probe searches, in creation units: world units at the body's scale of one, and multiplied by its scale, as its shapes are. Beyond MaxReach, or at zero or less, is refused. A probe that finds nothing eases the correction out rather than reaching at nothing.
   */
  reach?: DocumentScalar;
  /**
   * KindSurface: how far off the hit surface, along its normal, the tip is placed, in creation units as Reach is (null = 0 — the tip lands on the surface). The thickness of a boot's sole or the gap a claw keeps.
   */
  standoff?: DocumentScalar;
  /**
   * KindSurface: how far back against Direction from the tip the probe starts, in creation units as Reach is (null = 0 — the probe starts at the tip); it still searches Reach past the tip. A tip the pose carries into a surface finds that surface's face rather than the inside of the solid: a foot that swings into a stair's next riser finds the top of its tread. Below zero, or beyond MaxLift, is refused.
   */
  lift?: DocumentScalar;
  /**
   * KindBody: the population entity index whose pose is the target, fixed in the document. A body target names this or Reference, never both.
   */
  index?: number | null;
  /**
   * KindBody: the offset from that body's root (or its Part), in the creation's frame, riding the target's attitude (null = the point exactly). KindShape: a point in the creation at rest, in its frame, that rides Shape's motion (null = the shape's own origin).
   */
  offset?: DocumentVector3;
  /**
   * KindState: a state.<row>[.<key>] reference to a text cell spelling a world-space [x, y, z], read at the frame's tick — a target a rule, a console write, or another system publishes. KindBody: a reference to a numeric cell holding the target body's population index, read as stored truth each frame: a whole number naming an active body selects it, and any other value or none selects none, so a rule clears the target by clearing the cell or writing -1. The containing world refuses a row it does not declare.
   */
  reference?: string | null;
  /**
   * KindShape: the name of a shape of the same creation the point rides. It may not be a bone or the tip of the effector's own chain, nor hang from one, and no effector declared later may write it or a shape it hangs from, so the solve reads the shape's final pose for the frame.
   */
  shape?: string | null;
  /**
   * KindBody (optional): a part id the target body's look publishes; the point is that part's anchor as last drawn, and the body's root when its look publishes no such part.
   */
  part?: string | null;
};

export type CreationFaceDocument = {
  /**
   * The face's name (a wiring handle — face by default).
   */
  name: string;
  /**
   * The shape whose surface is the screen (a Id; -1/null = the whole creation's canonical face surface, resolved by the consumer).
   */
  shapeId?: number | null;
  /**
   * The feed this face shows when nothing else is wired, as a source token a consuming world resolves through a closed four-token map — none (unbound glass), test (the test pattern), and camera:<name> / feed:<name> (a View of the named camera, resolved against the placement's derived creation-eye feeds then the world's own camera rows). An unrecognized token (including a bare named:emotes, which named a host registry no world provides) shows unbound glass. Null = unbound glass until a world's face override wires a feed.
   */
  defaultSource?: string | null;
};

export type CreationFlowBendDocument = {
  /**
   * The creation palette slot supplying the shared flow.
   */
  slot: number;
  /**
   * The positive local height above the root at which the bend reaches full weight.
   */
  height: number;
  /**
   * The maximum lateral offset in creation units. Zero keeps the copy rigid.
   */
  distance: number;
};

export type CreationNoiseDocument = {
  /**
   * The base lattice frequency, cells per creation unit (clamped to (0, MaxFrequency]).
   */
  frequency: number;
  /**
   * The peak displacement in creation units, scaled with the stamp (clamped to (0, MaxAmplitude]; zero drops the facet).
   */
  amplitude: number;
  /**
   * The fBm octave count (null = 4; clamped to 1..MaxNoiseOctaves).
   */
  octaves?: number | null;
  /**
   * The per-octave amplitude factor (null = 0.5; clamped to [MinGain, MaxGain]).
   */
  gain?: number | null;
  /**
   * The per-octave frequency factor (null = 2; clamped to [MinLacunarity, MaxLacunarity]).
   */
  lacunarity?: number | null;
  /**
   * The hash seed folded into every lattice corner (null = 0).
   */
  seed?: number | null;
  /**
   * The regions that scale the relief's displacement down (null = none), in authored order: each entry's weight multiplies the relief, so a basin, a pad or a path stands where its shapes put it (CreationReliefMaskDocument).
   */
  masks?: (CreationReliefMaskDocument | null)[] | null;
};

export type CreationPartDocument = {
  /**
   * The ordinal, case-sensitive identifier an entity-part anchor or a mask names. Part ids are local to the creation; the engine reserves none.
   */
  id: string;
  /**
   * The stable Id whose dynamic pose the part publishes.
   */
  shapeId: number;
  /**
   * The names of the shapes the part covers, each with every shape that hangs from it through Parent; null covers the anchor shape and what hangs from it. A subtree rather than a list, so a hand stays a hand when a finger gains a segment.
   */
  shapes?: (string | null)[] | null;
  /**
   * The ids of parts declared earlier whose shapes this part does not cover, so "the trunk without the arms" is sayable when the root carries the whole body. Parts may overlap: a later part never narrows an earlier one.
   */
  except?: (string | null)[] | null;
};

export type CreationPlantDocument = {
  /**
   * The Name whose wrapped phase the window is read against.
   */
  driver: string;
  /**
   * The phase interval [from, to] in radians, each in [0, 2π). A window whose from exceeds its to wraps through 0 — the half-cycle straddling the phase origin is as authorable as any other.
   */
  window: DocumentVector2;
  /**
   * The target influence outside the plant window while the driver is active, in [0, 1]. Null means 1 (continue following the target); 0 releases the tip to its authored swing. As the driver eases to rest, target influence returns to 1 so an idle limb can settle onto its surface.
   */
  swingWeight?: number | null;
  /**
   * The stepping latch the tip keeps while Driver is at rest (null = none, and a resting tip follows its target every frame) — see CreationReplantDocument.
   */
  replant?: CreationReplantDocument | null;
};

export type CreationReliefMaskDocument = {
  /**
   * The region's shapes, at least one: geometry only (type, name, pose, scale, exponent, rounding), each a box, a sphere, an ellipsoid, a superellipsoid, a capsule scaled alike in X and Z or a plane (Lower). A relief's masks hold at most MaxRegions shapes in all.
   */
  shapes: (ShapeDocument | null)[];
  /**
   * The band's width, in creation units, at least 2⁻¹²; snapped to a multiple of 2⁻¹² (SdfReliefBand).
   */
  fade: number;
  /**
   * Where the band starts, as a distance in creation units from the region's surface; negative starts it inside the region (null = 0). Snapped to a multiple of 2⁻¹²; the start, the fade and their sum lie within Limit units.
   */
  start?: number | null;
  /**
   * The weight on and inside the region, in [0, 1] (null = 0), snapped to a multiple of 2⁻¹⁶.
   */
  inside?: number | null;
  /**
   * The weight past the band, in [0, 1] (null = 1), snapped to a multiple of 2⁻¹⁶.
   */
  outside?: number | null;
};

export type CreationReplantDocument = {
  /**
   * The drift that starts a step, in creation units (world units at the body's scale of one, multiplied by its scale), in (0, MaxDistance].
   */
  distance: number;
  /**
   * The step's duration, seconds, in (0, MaxSeconds].
   */
  seconds: number;
  /**
   * The arc's peak lift, in creation units as Distance is, in [0, MaxHeight].
   */
  height: number;
  /**
   * The drift that starts a step while the driver runs, in creation units as Distance is, in (0, MaxDistance]; longer than the slip an ordinary stride leaves. Omitted (null), a moving stance holds its point for its whole window.
   */
  stride?: number | null;
};

export type CreationSoundDocument = {
  /**
   * The sound's name (a wiring handle — sound by default; unique within the creation).
   */
  name: string;
  /**
   * The shape the voice emits from (a Id; null = the creation's root). A sound naming a missing shape is dropped at load (the post-edit-deletion self-heal, mirroring faces).
   */
  shapeId?: number | null;
  /**
   * The voice's puck.synthesizer-patch.v1 patch, inline (validated through the synth family's own canonicalizer as part of creation validation).
   */
  patch: SynthPatchDocument;
  /**
   * The emitter level (null = 1 — unity).
   */
  level?: number | null;
  /**
   * The audible support radius in world units (null = the consuming world's default speaker radius).
   */
  radius?: number | null;
};

/**
 * What a StateCycle cell reads: the rotation as a step count, a fraction of a turn or a unit-rotation component, or the rotation carried along a symmetry-lattice orbit as a node index, its ring or a projected coordinate. The integer outputs belong to Int cells and the fixed outputs to Fixed cells.
 */
export type CycleOutput = "Step" | "Turns" | "Cos" | "Sin" | "Node" | "ProjectionX" | "ProjectionY" | "Ring";

export type DisplayColorSpace = "Srgb" | "Hdr10" | "ScRgb";

export type DocumentIdentifier = string;

export type DocumentIdentifierList = DocumentIdentifier[];

export type DocumentQuaternion = [number, number, number, number] | string;

export type DocumentScalar = number | string;

export type DocumentVector2 = [number, number] | string;

export type DocumentVector3 = [number, number, number] | string;

export type DocumentWriteMask = string;

export type DoubleList = number[];

export type DrawTiming = "Boot" | "TickPeriod" | "Event";

export type DynamicsRow = {
  /**
   * The row's stable name, unique within the section — the spelling every consumer's own dynamics/row reference resolves against.
   */
  name: string;
  /**
   * The natural frequency f, Hz. Must be finite and positive; higher is snappier. A value that rounds to zero at Q16, or whose derived oscillation rate is too close to critical to resolve at the Q32 coefficient scale, is refused (the document project's validator refuses it by name).
   */
  f: number;
  /**
   * The damping ratio ζ (dimensionless). 0 rings forever; <1 overshoots and rings down; 1 is critically damped (the fastest approach that never overshoots); >1 is overdamped (slower, still no overshoot).
   */
  zeta: number;
  /**
   * The initial response r (dimensionless). 0 eases in from rest; >0 reacts immediately to the target's own motion; >1 overshoots the target's motion before settling; <0 anticipates by initially moving opposite the target's motion.
   */
  r: number;
};

/**
 * A comparison as a document spells it: one of the six comparison operations of ExpressionOp (Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual), named by its member name exactly. Another operation's name, another casing, and a number are refused on read.
 */
export type ExpressionComparison = "Equal" | "NotEqual" | "Less" | "LessOrEqual" | "Greater" | "GreaterOrEqual";

/**
 * A comparison as a document spells it: one of the six comparison operations of ExpressionOp (Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual), named by its member name exactly. Another operation's name, another casing, and a number are refused on read.
 */
export type ExpressionComparisonNonNullable = "Equal" | "NotEqual" | "Less" | "LessOrEqual" | "Greater" | "GreaterOrEqual";

/**
 * The one expression IR: a postfix program a world rule, decision, cartridge step, or flock affinity evaluates. Each instruction either pushes a value or consumes preceding values; the compiler proves stack shape and numeric kind before simulation begins.
 */
export type ExpressionProgram = {
  /**
   * The postfix instructions, in evaluation order.
   */
  instructions: ShapeNonNullable33[];
  /**
   * Gets the subprograms referenced by calls, folds, and lexical bindings. The compiler refuses cycles and caps the number of callable subprograms at RuleCapacity.MaxSubprograms.
   */
  subprograms?: ShapeNonNullable34[];
  [k: string]: unknown;
};

/**
 * The one expression IR: a postfix program a world rule, decision, cartridge step, or flock affinity evaluates. Each instruction either pushes a value or consumes preceding values; the compiler proves stack shape and numeric kind before simulation begins.
 */
export type ExpressionProgramNonNullable = {
  /**
   * The postfix instructions, in evaluation order.
   */
  instructions: ShapeNonNullable43[];
  /**
   * Gets the subprograms referenced by calls, folds, and lexical bindings. The compiler refuses cycles and caps the number of callable subprograms at RuleCapacity.MaxSubprograms.
   */
  subprograms?: ShapeNonNullable44[];
  [k: string]: unknown;
};

/**
 * The one expression IR: a postfix program a world rule, decision, cartridge step, or flock affinity evaluates. Each instruction either pushes a value or consumes preceding values; the compiler proves stack shape and numeric kind before simulation begins.
 */
export type ExpressionProgramNonNullable2 = {
  /**
   * The postfix instructions, in evaluation order.
   */
  instructions: ShapeNonNullable53[];
  /**
   * Gets the subprograms referenced by calls, folds, and lexical bindings. The compiler refuses cycles and caps the number of callable subprograms at RuleCapacity.MaxSubprograms.
   */
  subprograms?: ShapeNonNullable54[];
  [k: string]: unknown;
};

/**
 * Counts every assignment a compatibility solve admits, by searching on past each one it finds; written beside a solve's answer, so a solve that finds none records only its verdict.
 */
export type FiniteCount = {
  /**
   * The integer slot receiving the count: exact when the search finished, otherwise how many it found before its budget ran out, a lower bound.
   */
  into: StateChannelRefNonNullable;
  /**
   * The work units the count may spend, the same units as the solve's own budget and apart from it: counting can cost exponentially more than finding one answer.
   */
  budget: number;
  /**
   * An optional integer slot receiving 1 when the count is exact and 0 when it is a lower bound.
   */
  exact?: StateChannelRefNonNullable;
};

/**
 * Allowed values of a right unknown indexed by a left unknown's value ordinal.
 */
export type FiniteRelation = {
  /**
   * The left unknown's ordinal in the solve's variable list.
   */
  left: number;
  /**
   * The right unknown's ordinal in the solve's variable list.
   */
  right: number;
  /**
   * One right-value mask per left value; omitted entries support nothing.
   */
  allowed: number[];
};

/**
 * A finite unknown whose selected ordinal is written to a state slot.
 */
export type FiniteUnknown = {
  /**
   * The destination integer slot.
   */
  into: StateChannelRefNonNullable;
  /**
   * The possible ordinals, represented as a signed 64-bit mask.
   */
  domain: number;
  /**
   * Optional integer slot holding a live mask to intersect with the declared domain.
   */
  from?: StateChannelRefNonNullable;
};

export type FrameDocument = {
  /**
   * The frame's name (rest is the live pose).
   */
  name: string;
  /**
   * The per-shape transform snapshots, keyed by shape id.
   */
  transforms: (FrameTransformDocument | null)[];
};

export type FrameTransformDocument = {
  /**
   * The shape id the snapshot belongs to.
   */
  id: number;
  /**
   * The pose position.
   */
  position: DocumentVector3;
  /**
   * The pose orientation.
   */
  rotation: DocumentQuaternion;
};

/**
 * One weighted alternative of a GeneratorContext: the token it emits, its relative weight, and the context the walk moves into after it is picked. The authored Next is what makes this a real Markov process rather than a bag of independent draws — the context key is the process state, so an author folds exactly as much history into it as the chain needs.
 */
export type GeneratorAlternative = {
  /**
   * The opaque game-authored token this alternative emits. The engine never interprets it; it is space-joined with the emission's other tokens and written into the target text cell. Bounded by MaxTokenLength.
   */
  token: string;
  /**
   * The alternative's positive relative weight. At least one alternative in a context must carry a non-zero weight.
   */
  weight: number;
  /**
   * The context the walk moves into after this alternative is picked. Must name a declared Key; naming a context that declares NO alternatives ends the emission (a terminal is a context with nothing to say, never a reserved token spelling).
   */
  next: CellName;
  /**
   * How many units of this alternative one pass holds, at least one; null is one. Under WithReplacement a multiplicity only scales the weight; under an exhausting mode each unit is drawn once per pass. A context's units total at most MaxEntriesPerSet.
   */
  multiplicity?: number | null;
};

/**
 * One named context of a StateGenerator — the state the walk may be sitting in and the weighted alternatives it may pick while there. A context declaring NO alternatives is TERMINAL: reaching it ends the emission.
 */
export type GeneratorContext = {
  /**
   * The stable context key, unique within the generator.
   */
  key: CellName;
  /**
   * The weighted alternatives out of this context, or empty for a terminal context.
   */
  alternatives?: GeneratorAlternative[] | null;
};

export type GeneratorContextVariant2 = {
  /**
   * The stable context key, unique within the generator.
   */
  key: CellName;
  /**
   * The weighted alternatives out of this context, or empty for a terminal context.
   */
  alternatives?: (GeneratorAlternative | null)[] | null;
};

/**
 * A source's extended-generator facet: an authored Pcg32Extended table replacing that generator's own self-seeding, so a site drawing from it is k-dimensionally equidistributed rather than merely 1-dimensionally so. The table is document data, exactly one rebuild cost (GeneratorEngine caches the built generator beside the cursor it corresponds to) — nothing about the site's persisted shape changes.
 */
export type GeneratorExtended = {
  /**
   * The extension table size: a power of two from MinExtendedTableSize to MaxExtendedTableSize.
   */
  k: number;
  /**
   * The whole extension table, exactly K words — or null when Script authors it instead.
   */
  table?: number[] | null;
  /**
   * Up to K values in the source's own output space, authoring the site's first draws directly — or null when Table is authored instead.
   */
  script?: number[] | null;
};

/**
 * How a StateGenerator's entries — a Markov context's alternatives, or a weighted numeric source's outcomes — are consumed: the multiset-sampling vocabulary. Authored, never inferred: exhaustion behaviour is a declaration, not a fallback the engine picks.
 */
export type GeneratorMode = "WithReplacement" | "WithoutReplacement" | "RestartOnExhaustion" | "LowDiscrepancy" | "Stratified";

export type GeneratorRow = {
  /**
   * The source's name, unique within the section, and the spelling a site's Source resolves against.
   */
  name: CellName;
  /**
   * The source itself.
   */
  generator: StateGeneratorVariant2;
};

/**
 * The closed vocabulary of a StateGenerator's draw shape — which of its fields are read, and what one emission produces: a Markov text walk, a multiset draw, a uniform range, a weighted numeric table, and a raw stream draw are sources of one family, never parallel primitives with their own seeding, cursoring, and refusal stories.
 */
export type GeneratorSource = "Markov" | "UniformRange" | "WeightedNumeric" | "StreamDraw" | "SymmetryOrbit" | "UniformPlane";

/**
 * One numeric outcome of a WeightedNumeric source: the raw value it writes and its relative weight — the numeric twin of GeneratorAlternative, minus Token (nothing to join into text) and Next (a numeric draw is one terminal pick, never a walk).
 */
export type GeneratorWeightedNumeric = {
  /**
   * The raw value this outcome writes on selection (a plain integer for Int, raw FixedQ4816 bits for Fixed).
   */
  value: number;
  /**
   * The outcome's relative weight, fed straight to Puck.Maths.WeightedSampler's exact ulong overload. At least one outcome must carry a non-zero weight.
   */
  weight: number;
  /**
   * How many units of this outcome one pass holds, at least one; null is one. Under WithReplacement a multiplicity only scales the weight; under an exhausting mode each unit is drawn once per pass, so an outcome that should come out twice per pass declares 2 rather than being authored twice. A source's units total at most MaxEntriesPerSet.
   */
  multiplicity?: number | null;
};

export type GpuPixelFormat = "r8g8b8a8" | "b8g8r8a8";

export type GpuSamplerFilter = "Nearest" | "Linear";

export type GrantSubject = string;

export type Grantee = string;

export type GraphCell = {
  /**
   * The id edges name it by; distinct within the graph.
   */
  id: string;
  /**
   * The centre, relative to the topology's origin, in world units.
   */
  centre: DocumentVector3;
};

export type GraphDirection = {
  /**
   * The direction's name, as rules and patterns spell it.
   */
  name: string;
  /**
   * The direction an edge is followed back along; a symmetric link names itself.
   */
  opposite: string;
};

export type GraphEdge = {
  /**
   * The source cell id.
   */
  from: string;
  /**
   * The destination cell id.
   */
  to: string;
  /**
   * The direction slot.
   */
  direction: CellName;
  /**
   * Whether the reverse edge is left unfilled (a ladder, a one-way street).
   */
  oneWay?: boolean;
};

/**
 * What an observer learns about a row's cells it may not read.
 */
export type HiddenCells = "Omit" | "Count" | "Placeholder";

export type IReadOnlyDictionaryStringJsonElement = {
  [k: string]: unknown;
};

export type Int32List = number[];

export type Int64List = number[];

export type IntentSource = "Live" | "Idle" | ShapeNonNullable8;

/**
 * Chooses one item per group under a shared nonnegative capacity and additive integer value (the multiple-choice knapsack).
 */
export type KnapsackModel = {
  /**
   * Per-group weights indexed by item ordinal.
   */
  weights: (Int32List | null)[];
  /**
   * Per-group values in the same order.
   */
  values: (Int32List | null)[];
  /**
   * The current integer capacity slot.
   */
  capacity: StateChannelRefNonNullable;
  /**
   * Validate the saved choices without changing them.
   */
  checkOnly?: boolean;
  /**
   * An optional integer slot receiving the maximum total value of a successful solve.
   */
  optimum?: StateChannelRefNonNullable;
  /**
   * An optional integer slot receiving how many different choices reach that maximum (clamped at the largest integer), so an author learns whether the answer is the only best one.
   */
  ties?: StateChannelRefNonNullable;
  /**
   * An optional integer slot read to pick among the equally good choices: choice n in item order, counted from 0 (the default, and the lowest item numbers), taken modulo the tie count, so any draw selects one.
   */
  variant?: StateChannelRefNonNullable;
};

export type LatticeTopology = LatticeTopologyGrid | LatticeTopologyRing | LatticeTopologyHex | LatticeTopologyBox | LatticeTopologyGraph | LatticeTopologyTiling | WorldFieldTopology | null;

export type LatticeTopologyBox = {
  $type?: "box";
  /**
   * Cells along +X.
   */
  width: number;
  /**
   * Cells along +Z.
   */
  depth: number;
  /**
   * Cells along +Y.
   */
  layers: number;
  /**
   * The world-space height of one layer, so a position's Y above the origin resolves to a layer the way X and Z resolve to a column; positive.
   */
  layerHeight: number;
  /**
   * See Directions.
   */
  directions?: (TopologyDirection | null)[] | null;
  /**
   * See ElementAliases.
   */
  elementAliases?: (TopologyElementAlias | null)[] | null;
  /**
   * The topology's name — what a row's cellsOf domain references.
   */
  name: string;
  /**
   * The minimum corner, world units.
   */
  origin: DocumentVector3;
  /**
   * The cubic cell edge, world units.
   */
  cellSize: number;
};

export type LatticeTopologyGraph = {
  $type?: "graph";
  /**
   * The cells, in ordinal order.
   */
  cells: (GraphCell | null)[];
  /**
   * The direction slots, each naming its opposite (possibly itself).
   */
  directions: (GraphDirection | null)[];
  /**
   * The edges.
   */
  edges: (GraphEdge | null)[];
  /**
   * The topology's name — what a row's cellsOf domain references.
   */
  name: string;
  /**
   * The minimum corner, world units.
   */
  origin: DocumentVector3;
  /**
   * The cubic cell edge, world units.
   */
  cellSize: number;
};

export type LatticeTopologyGrid = {
  $type?: "grid";
  /**
   * Cells along +X.
   */
  width: number;
  /**
   * Cells along +Z.
   */
  depth: number;
  /**
   * Wrapped axes.
   */
  wrap?: TopologyWrap;
  /**
   * The vertical half-extent about the origin's Y a position must lie within to resolve to a cell (cellOf); 0 resolves any height, so a piece on the floor beneath a table still reads as on its square.
   */
  band?: number;
  /**
   * See Directions.
   */
  directions?: (TopologyDirection | null)[] | null;
  /**
   * See ElementAliases.
   */
  elementAliases?: (TopologyElementAlias | null)[] | null;
  /**
   * The topology's name — what a row's cellsOf domain references.
   */
  name: string;
  /**
   * The minimum corner, world units.
   */
  origin: DocumentVector3;
  /**
   * The cubic cell edge, world units.
   */
  cellSize: number;
};

export type LatticeTopologyHex = {
  $type?: "hex";
  /**
   * The axial hexagon radius.
   */
  radius: number;
  /**
   * See Directions.
   */
  directions?: (TopologyDirection | null)[] | null;
  /**
   * See ElementAliases.
   */
  elementAliases?: (TopologyElementAlias | null)[] | null;
  /**
   * The topology's name — what a row's cellsOf domain references.
   */
  name: string;
  /**
   * The minimum corner, world units.
   */
  origin: DocumentVector3;
  /**
   * The cubic cell edge, world units.
   */
  cellSize: number;
};

export type LatticeTopologyRing = {
  $type?: "ring";
  /**
   * The cycle length.
   */
  width: number;
  /**
   * See Directions.
   */
  directions?: (TopologyDirection | null)[] | null;
  /**
   * See ElementAliases.
   */
  elementAliases?: (TopologyElementAlias | null)[] | null;
  /**
   * The topology's name — what a row's cellsOf domain references.
   */
  name: string;
  /**
   * The minimum corner, world units.
   */
  origin: DocumentVector3;
  /**
   * The cubic cell edge, world units.
   */
  cellSize: number;
};

export type LatticeTopologyTiling = {
  $type?: "tiling";
  /**
   * The tiling.
   */
  family: TilingFamily;
  /**
   * The patch radius in edge lengths, at least 1.
   */
  radius: number;
  /**
   * The topology's name — what a row's cellsOf domain references.
   */
  name: string;
  /**
   * The minimum corner, world units.
   */
  origin: DocumentVector3;
  /**
   * The cubic cell edge, world units.
   */
  cellSize: number;
};

export type MemberRefKind = "Local" | "Verified";

export type MotionMoveFrame = "Heading" | "World" | "Aim";

export type MotionScalarEnvelope = {
  /**
   * The least admitted value (inclusive).
   */
  min?: number;
  /**
   * The greatest admitted value (inclusive) — WorldDefinitionValidator refuses Max < Min by name. Equal to Min pins the scalar outright regardless of what a profile requests.
   */
  max?: number;
};

export type MutationKindMask = string;

/**
 * A presentation fact an overlay element's OverlayPredicate reads. Every fact is per local seat and never enters the simulation; a world-scope element (a hud.panels row) reads a fact as true when it holds for any joined local seat.
 */
export type OverlayFact = "SeatInput" | "PointerMotion" | "WheelOpen" | "ConsoleOpen" | "SeatCameraApplication" | "ScreenFramed" | "FrameCapture";

/**
 * An overlay element's visibility condition — the presentation twin of ActionPredicate, over OverlayFacts. Absent on an element means always visible.
 */
export type OverlayPredicate = OverlayPredicateNow | OverlayPredicateRecently | OverlayPredicateAll | OverlayPredicateAny | OverlayPredicateNot | OverlayPredicateSpeaking | OverlayPredicateNear | OverlayPredicateState | OverlayPredicateReading | null;

/**
 * Every predicate holds.
 */
export type OverlayPredicateAll = {
  $type?: "all";
  predicates: OverlayPredicateListNonNullable;
};

/**
 * At least one predicate holds.
 */
export type OverlayPredicateAny = {
  $type?: "any";
  predicates: OverlayPredicateList;
};

export type OverlayPredicateList = (OverlayPredicateNullable | null)[];

export type OverlayPredicateListNonNullable = (OverlayPredicateNullable | null)[];

/**
 * The subject is within Distance world units of Of (the enclosing seat's avatar when null), read off the presentation poses each frame; an unresolvable subject is infinitely far.
 */
export type OverlayPredicateNear = {
  $type?: "near";
  subject: OverlaySubject;
  distance: number;
  of?: OverlaySubjectNullable | null;
};

/**
 * The predicate does not hold.
 */
export type OverlayPredicateNot = {
  $type?: "not";
  predicate: OverlayPredicate;
};

/**
 * The fact holds this frame.
 */
export type OverlayPredicateNow = {
  $type?: "now";
  fact: OverlayFact;
};

/**
 * An overlay element's visibility condition — the presentation twin of ActionPredicate, over OverlayFacts. Absent on an element means always visible.
 */
export type OverlayPredicateNullable = OverlayPredicateNow | OverlayPredicateRecently | OverlayPredicateAll | OverlayPredicateAny | OverlayPredicateNot | OverlayPredicateSpeaking | OverlayPredicateNear | OverlayPredicateState | OverlayPredicateReading | null;

/**
 * A named presentation reading is present and nonzero (or has nonempty text). Missing and unmeasured sources do not hold. This predicate never reads simulation state.
 */
export type OverlayPredicateReading = {
  $type?: "reading";
  /**
   * The registered source name.
   */
  name: string;
};

/**
 * The fact held within the last WindowSeconds.
 */
export type OverlayPredicateRecently = {
  $type?: "recently";
  /**
   * The fact whose recency is tested.
   */
  fact: OverlayFact;
  /**
   * How long after the fact last held the predicate still holds in full.
   */
  windowSeconds: number;
  /**
   * How long after the window the predicate's PRESENCE eases from 1 to 0 — a surface reading presence rather than the boolean fades out instead of cutting, and the predicate still HOLDS (presence above 0) throughout the fade. 0 cuts at the window's end.
   */
  fadeSeconds?: number;
};

/**
 * The subject spoke within the last WindowSeconds — a chat line, a dialogue line, a live voice: every speech path stamps the same presentation clock, so the predicate reads one fact whatever produced it. Presence eases across FadeSeconds after the window like Recently.
 */
export type OverlayPredicateSpeaking = {
  $type?: "speaking";
  subject: OverlaySubject;
  windowSeconds: number;
  fadeSeconds?: number;
};

/**
 * A state cell compares to a literal: Binding is state.<row>[.<key>], and exactly one of Value (numeric rows) or Text (text rows, compared ordinally; only Equal/NotEqual) is authored. The same cell a bar's layoutCell or a wheel sector writes.
 */
export type OverlayPredicateState = {
  $type?: "state";
  binding: string;
  comparison?: ExpressionComparison;
  value?: number | null;
  text?: string | null;
};

/**
 * Who a subject-bearing presentation predicate is about — a seat's avatar, a placement, an entity, or a quantifier over seats or speakers. Presentation-only: a subject resolves to a body through the seat's perceived body (so possession follows) and never enters the simulation.
 */
export type OverlaySubject = OverlaySubjectSeat | OverlaySubjectPlacement | OverlaySubjectEntity | OverlaySubjectAnySeat | OverlaySubjectRecentSpeaker | null;

/**
 * Any joined local seat's avatar — the predicate holds when it holds for at least one.
 */
export type OverlaySubjectAnySeat = {
  $type?: "anySeat";
};

/**
 * A population entity by 0-based index.
 */
export type OverlaySubjectEntity = {
  $type?: "entity";
  index: number;
};

/**
 * Who a subject-bearing presentation predicate is about — a seat's avatar, a placement, an entity, or a quantifier over seats or speakers. Presentation-only: a subject resolves to a body through the seat's perceived body (so possession follows) and never enters the simulation.
 */
export type OverlaySubjectNullable = OverlaySubjectSeat | OverlaySubjectPlacement | OverlaySubjectEntity | OverlaySubjectAnySeat | OverlaySubjectRecentSpeaker | null;

/**
 * A placement instance, optionally one of its shapes.
 */
export type OverlaySubjectPlacement = {
  $type?: "placement";
  placementId: string;
  shapeId?: number | null;
};

/**
 * The body that most recently spoke (see Speaking); nothing until something has.
 */
export type OverlaySubjectRecentSpeaker = {
  $type?: "recentSpeaker";
};

/**
 * A local seat's avatar — null is the enclosing seat scope (the seat whose panel, bar, or camera is being evaluated), an explicit number is 1-based like Camera.Seat.
 */
export type OverlaySubjectSeat = {
  $type?: "seat";
  number?: number | null;
};

export type OwnershipEscrow = {
  /**
   * The principal that placed the subject into escrow — the sole reclaim beneficiary.
   */
  offerer?: Principal;
  /**
   * The principal named to accept the subject — the sole accept beneficiary. Never equal to Offerer (refused by name — an offer to oneself is not a trade).
   */
  recipient?: Principal;
  /**
   * The server tick at or after which WorldMutation.SettleOwnership's reclaim admits — the same tick unit EpochTick already rides. Before this tick, only an accept by Recipient can resolve the escrow.
   */
  deadlineTick?: number;
};

export type OwnershipOwner = {
  /**
   * Whether the owner is a bare principal, a group, or an escrow row.
   */
  kind?: OwnershipOwnerKind;
  /**
   * The owning principal for Principal; null otherwise. A principal is never a group — a group owner is spelled through GroupId, so the two branches never overlap.
   */
  principal?: Principal | null;
  /**
   * The owning group's id for Group; null otherwise.
   */
  groupId?: string | null;
  /**
   * The escrow payload for Escrow; null otherwise.
   */
  escrow?: OwnershipEscrow | null;
};

export type OwnershipOwnerKind = "Principal" | "Group" | "Escrow";

export type OwnershipSubject = {
  /**
   * The subject flavor.
   */
  kind?: OwnershipSubjectKind;
  /**
   * The subject's stable id — a group id for Group.
   */
  id?: string;
};

export type OwnershipSubjectKind = "Group";

export type PaletteAttachDocument = {
  /**
   * The base's palette slot, zero-based.
   */
  slot: number;
  /**
   * The entry the slot takes while the attachment is attached, in place of the base's own; only a slot the base marks open (Open) takes one. Null leaves the slot's values to the base.
   */
  define?: PaletteEntryDocument | null;
  /**
   * The paints drawn over the slot's own: after the base's paints, or the defining entry's, and after those every earlier attachment adds, in choice order. Null or empty adds none.
   */
  paints?: (PalettePaintDocument | null)[] | null;
};

/**
 * One palette entry on the wire (mirrors SdfMaterial with document-doctrine nullability).
 */
export type PaletteEntryDocument = {
  /**
   * The base color as #RRGGBB (see HexColor).
   */
  color: string;
  /**
   * The emissive luminance, in nits, the colour tints (null = 0 — optional members are nullable and normalized at load).
   */
  emissive?: number | null;
  /**
   * The specular strength (null = the material default).
   */
  specular?: number | null;
  /**
   * The GGX roughness in [0, 1] (null = DefaultRoughness) — see SdfMaterial for the roughness-floor formula. A document still spelling shininess is an unmapped member and is refused.
   */
  roughness?: number | null;
  /**
   * The fresnel edge-lift strength in [0, 1] (null = 0 — no lift) — see SdfMaterial.
   */
  sheen?: number | null;
  /**
   * The metalness in [0, 1] (null = 0 — dielectric) — see SdfMaterial.
   */
  metal?: number | null;
  /**
   * The clearcoat strength in [0, 1] (null = 0 — no coat) — see SdfMaterial.
   */
  coat?: number | null;
  /**
   * Optional generic coverage and reveal surfaces.
   */
  weathering?: PaletteWeatheringDocument | null;
  /**
   * The wrap-lighting share in [0, 1] (null = 0 — the plain Lambert term) — see Wrap.
   */
  wrap?: number | null;
  /**
   * The shading-normal broadening in [0, 1] (null = 0 — no broadening) — see Soften.
   */
  soften?: number | null;
  /**
   * The fill tint as #RRGGBB or a state binding (null = black — no fill) — see Fill.
   */
  fill?: string | null;
  /**
   * Optional refractive paint layer.
   */
  inset?: PaletteInsetDocument | null;
  /**
   * The color multiplying outgoing indirect reflectance and emission, as #RRGGBB or a state binding; null means white.
   */
  bleed?: string | null;
  /**
   * The finite nonnegative gain on received indirect light; null means one.
   */
  receive?: number | null;
  /**
   * The render lane whose saturated value scales Emissive at shading time: 0 to 3 an inhabited body's own look lanes (a placement without them reads zero), 4 to 7 the world's render.lanes (SdfLanes). Null keeps the emissive static.
   */
  emissiveLane?: number | string | null;
  /**
   * The slot's glass (PaletteGlassDocument), whose tint is Color and whose frost is Roughness; null keeps the slot opaque.
   */
  glass?: PaletteGlassDocument | null;
  /**
   * The slot's own shade style (ShadeStyleDocument, on unless it says enabled: false, which keeps the slot continuous); null shades the slot with the world's default style (render.styled).
   */
  styled?: ShadeStyleDocument | null;
  /**
   * The slot's styles chosen live by a state cell (PaletteStyleSelectDocument), whose case replaces Styled while the cell names one; null keeps Styled.
   */
  styleSelect?: PaletteStyleSelectDocument | null;
  /**
   * The slot's flow layer (PaletteFlowDocument): shading that moves along an authored flow over still geometry; null moves nothing.
   */
  flow?: PaletteFlowDocument | null;
  /**
   * The slot's shade program (ShadeReference), or null for the world's default.
   */
  shade?: ShadeReference;
  /**
   * Whether the slot's shapes cast shadows (null = true). A shape whose every slot says false casts none (CastsNoShadow): a body that stands between the surfaces and its own light, a star's ball or a lamp's bulb, lights them instead of shadowing them.
   */
  castsShadow?: boolean | null;
  /**
   * The share, in [0, 1], of the viewing eye's adaptation the slot's emission follows as it is seen (null = 0, a lamp's emission): one shows the colour at display white under every exposure, as a display's face reads the same by day and by night. The light the slot casts follows the same share (see EmissiveAdaptation).
   */
  emissiveAdaptation?: number | null;
  /**
   * Whether a creation attached to this one may define the slot outright (Define): the values here draw while no attachment does. Null or false keeps the slot the creation's own, so an attachment can add paints to it but never replace it.
   */
  open?: boolean | null;
  /**
   * Gets up to MaxPalettePaints paints, each drawn over the one before; null or empty paints none. The list is owned (a lattice field's material sits in a cached state row).
   */
  paints?: (PalettePaintDocument | null)[] | null;
};

export type PaletteEntryDocumentVariant2 = {
  /**
   * The base color as #RRGGBB (see HexColor).
   */
  color: string;
  /**
   * The emissive luminance, in nits, the colour tints (null = 0 — optional members are nullable and normalized at load).
   */
  emissive: number | null;
  /**
   * The specular strength (null = the material default).
   */
  specular: number | null;
  /**
   * The GGX roughness in [0, 1] (null = DefaultRoughness) — see SdfMaterial for the roughness-floor formula. A document still spelling shininess is an unmapped member and is refused.
   */
  roughness: number | null;
  /**
   * The fresnel edge-lift strength in [0, 1] (null = 0 — no lift) — see SdfMaterial.
   */
  sheen?: number | null;
  /**
   * The metalness in [0, 1] (null = 0 — dielectric) — see SdfMaterial.
   */
  metal?: number | null;
  /**
   * The clearcoat strength in [0, 1] (null = 0 — no coat) — see SdfMaterial.
   */
  coat?: number | null;
  /**
   * Optional generic coverage and reveal surfaces.
   */
  weathering?: PaletteWeatheringDocumentVariant2 | null;
  /**
   * The wrap-lighting share in [0, 1] (null = 0 — the plain Lambert term) — see Wrap.
   */
  wrap?: number | null;
  /**
   * The shading-normal broadening in [0, 1] (null = 0 — no broadening) — see Soften.
   */
  soften?: number | null;
  /**
   * The fill tint as #RRGGBB or a state binding (null = black — no fill) — see Fill.
   */
  fill?: string | null;
  /**
   * Optional refractive paint layer.
   */
  inset?: PaletteInsetDocumentVariant2 | null;
  /**
   * The color multiplying outgoing indirect reflectance and emission, as #RRGGBB or a state binding; null means white.
   */
  bleed?: string | null;
  /**
   * The finite nonnegative gain on received indirect light; null means one.
   */
  receive?: number | null;
  /**
   * The render lane whose saturated value scales Emissive at shading time: 0 to 3 an inhabited body's own look lanes (a placement without them reads zero), 4 to 7 the world's render.lanes (SdfLanes). Null keeps the emissive static.
   */
  emissiveLane?: number | string | null;
  /**
   * The slot's glass (PaletteGlassDocument), whose tint is Color and whose frost is Roughness; null keeps the slot opaque.
   */
  glass?: PaletteGlassDocument | null;
  /**
   * The slot's own shade style (ShadeStyleDocument, on unless it says enabled: false, which keeps the slot continuous); null shades the slot with the world's default style (render.styled).
   */
  styled?: ShadeStyleDocument | null;
  /**
   * The slot's styles chosen live by a state cell (PaletteStyleSelectDocument), whose case replaces Styled while the cell names one; null keeps Styled.
   */
  styleSelect?: PaletteStyleSelectDocumentVariant2 | null;
  /**
   * The slot's flow layer (PaletteFlowDocument): shading that moves along an authored flow over still geometry; null moves nothing.
   */
  flow?: PaletteFlowDocument | null;
  /**
   * The slot's shade program (ShadeReference), or null for the world's default.
   */
  shade?: ShadeReference;
  /**
   * Whether the slot's shapes cast shadows (null = true). A shape whose every slot says false casts none (CastsNoShadow): a body that stands between the surfaces and its own light, a star's ball or a lamp's bulb, lights them instead of shadowing them.
   */
  castsShadow?: boolean | null;
  /**
   * The share, in [0, 1], of the viewing eye's adaptation the slot's emission follows as it is seen (null = 0, a lamp's emission): one shows the colour at display white under every exposure, as a display's face reads the same by day and by night. The light the slot casts follows the same share (see EmissiveAdaptation).
   */
  emissiveAdaptation?: number | null;
  /**
   * Whether a creation attached to this one may define the slot outright (Define): the values here draw while no attachment does. Null or false keeps the slot the creation's own, so an attachment can add paints to it but never replace it.
   */
  open?: boolean | null;
  /**
   * Gets up to MaxPalettePaints paints, each drawn over the one before; null or empty paints none. The list is owned (a lattice field's material sits in a cached state row).
   */
  paints?: PalettePaintDocumentVariant2[] | null;
};

/**
 * A palette slot's flow layer: the slot's shading moves along Velocity while its geometry stays still. A seeded noise pattern advects with the flow in two layers half a cycle apart, so neither restart shows, tilting the shading normal by Tilt times its slope and revealing Surface over Coverage of the slot (streaks, foam). The velocity is authored in the shader's frame, as the other palette layers are: for a creation, its own frame, turned with each placement; for a field row, world space; FrameWorld keeps it and the pattern in world space on any surface.
 */
export type PaletteFlowDocument = {
  /**
   * The flow, in units per second.
   */
  velocity: DocumentVector3;
  /**
   * The pattern's frequency, in cells per unit; positive (null = 1).
   */
  scale?: number | null;
  /**
   * How many times longer a pattern feature is along the flow than across; at least 1 (null = 1).
   */
  stretch?: number | null;
  /**
   * The seconds a layer advects before it restarts, in [0.25, 4096] (null = 1).
   */
  cycle?: number | null;
  /**
   * The normal tilt per unit slope of the pattern; non-negative (null = 0).
   */
  tilt?: number | null;
  /**
   * The share of the slot the pattern reveals Surface over, in [0, 1] (null = 0).
   */
  coverage?: number | null;
  /**
   * The coverage edge's width, in [0, 1] (null = 0.1).
   */
  softness?: number | null;
  /**
   * The surface the coverage reveals; required when Coverage is positive.
   */
  surface?: PaletteSurfaceDocument | null;
  /**
   * The pattern's seed (null = 0).
   */
  seed?: number | null;
  /**
   * The render lane whose value scales the velocity: 0 to 3 an inhabited body's look lanes (a placement without them reads zero and stands still), 4 to 7 the world's render.lanes (SdfLanes). Null keeps the velocity constant.
   */
  lane?: number | string | null;
  /**
   * The frame the velocity is authored in (null = Object).
   */
  frame?: SdfFlowFrame | null;
  /**
   * The render lane, as Lane, whose value saturated to [0, 1] scales Coverage. Null keeps the coverage constant.
   */
  coverageLane?: number | string | null;
  /**
   * A sphere in world coordinates within which the velocity varies.
   */
  region?: PaletteFlowRegionDocument | null;
  /**
   * The world render lane that rotates a world-space flow about +Y, in radians.
   */
  yawLane?: number | string | null;
  /**
   * The world render lane multiplying a world-space flow's pattern frequency.
   */
  scaleLane?: number | string | null;
};

/**
 * A localized flow velocity blended into the base velocity.
 */
export type PaletteFlowRegionDocument = {
  /**
   * Centre in world coordinates.
   */
  center: DocumentVector3;
  /**
   * Radius in world units over which the velocity blends back to the base, finite and positive.
   */
  radius: number;
  /**
   * Velocity at the centre in the flow's velocity frame, before placement scaling.
   */
  velocity: DocumentVector3;
};

/**
 * A glass slot's contact: the slot's flow coverage rises toward Coverage where the opaque surface behind the glass lies within Reach of the glass's surface along the view, so foam gathers at a step, a pier or a bank in the flow's own pattern. The slot's flow must name the surface its coverage reveals.
 */
export type PaletteGlassContactDocument = {
  /**
   * The distance, in creation units along the view from the glass surface to the opaque surface behind it, over which the added coverage falls to zero; positive.
   */
  reach: number;
  /**
   * The coverage added where the opaque surface touches the glass's, in [0, 1].
   */
  coverage: number;
};

/**
 * A palette slot's glass: the slot's shapes transmit what lies behind them, refracted and absorbed over the distance the view ray travels through the shape, and reflect their surroundings by Fresnel. The slot's color is the tint, the colour light takes on through Depth of the glass, and its roughness the frost. A glass slot's shapes bake and draw apart from the creation's opaque shapes: they never blend with them, a cut or engraving never carves them, and a pooled creation keeps them out of any group.
 */
export type PaletteGlassDocument = {
  /**
   * The thickness, in creation units, over which light takes on the tint; finite and positive. A part twice this thick reads twice as deep.
   */
  depth: number;
  /**
   * The index of refraction, in [1, 4]: 1 bends and reflects nothing, 1.5 is window glass, 1.49 acrylic (null = 1.5).
   */
  ior?: number | null;
  /**
   * The colour the glass scatters as a medium, the colour a deep body of it reads as under the light arriving at its surface (null = none).
   */
  scatter?: string | null;
  /**
   * How much the medium scatters, per creation unit, finite and non-negative; it also dims what lies behind (null = 0, no scattering).
   */
  scattering?: number | null;
  /**
   * Foam or a wet margin where an opaque surface behind the glass comes within reach of its surface, revealed through the slot's flow coverage (null = none).
   */
  contact?: PaletteGlassContactDocument | null;
  /**
   * Shadow extinction per creation unit, finite and non-negative (null = zero).
   */
  shadowDensity?: number | null;
  /**
   * How much of the glass's colour the light it passes carries onto what it lights, finite and non-negative: at 1 a pane colours the sunlit patch it casts as it colours what is seen through it (null = 0, no colour).
   */
  castsColor?: number | null;
};

/**
 * A paint plane in the winning dynamic frame, or world space when no slot owns the hit.
 */
export type PaletteInsetDocument = {
  origin: DocumentVector3;
  rotation: DocumentQuaternion;
  depth: number;
  ior: number;
  paint: PaletteRadialPaintDocument;
};

export type PaletteInsetDocumentVariant2 = {
  origin: DocumentVector3;
  rotation: DocumentQuaternion;
  depth: number;
  ior: number;
  paint: PaletteRadialPaintDocumentVariant2;
};

/**
 * A paint over the palette slot's surface: a primitive of the shape vocabulary, placed like a shape, whose inside (or, with a Stroke, the band within that distance of its surface) takes Color. It never changes the field or the bake; the views pass draws it crisp at the pixel. A plane stroked at a half-width paints a stripe, an extruded ellipse prism stroked paints a ring projected along its axis, and a thin sweep paints a curved line where it crosses the surface.
 */
export type PalettePaintDocument = {
  /**
   * The primitive, read as a shape's type: every primitive but a path profile.
   */
  type: SdfSolidPrimitive;
  /**
   * The paint's color, #RRGGBB or a state binding.
   */
  color: string;
  /**
   * The primitive's position (null = the frame's origin).
   */
  position?: DocumentVector3;
  /**
   * The primitive's rotation (null = identity).
   */
  rotation?: DocumentQuaternion;
  /**
   * The primitive's size, as a shape's scale (null = one).
   */
  scale?: DocumentVector3;
  /**
   * The half-width of the band painted about the primitive's surface, in the frame's units; null or zero fills the primitive.
   */
  stroke?: number | null;
  /**
   * The shape whose frame carries the paint, in that shape's local frame as a shape-riding volume is; null paints in the local frame of the shape whose surface it lands on, or world space on a static placement. A static placement draws no parented paint.
   */
  parent?: string | null;
  /**
   * Prism only: the top-to-bottom width ratio.
   */
  taper?: number | null;
  /**
   * Prism only: the cross-section; a path profile is refused.
   */
  profile?: SdfPrismProfileNullable | null;
  /**
   * Prism only: extrude or revolve.
   */
  lift?: SdfLiftNullable | null;
  /**
   * The edge-rounding radius, as a shape's.
   */
  rounding?: number | null;
  /**
   * The cap chamfer radius, as a shape's.
   */
  chamfer?: number | null;
  /**
   * Superellipsoid only: the exponent.
   */
  exponent?: number | null;
  /**
   * Sweep only: the curve, in the frame's units.
   */
  curve?: ShapeCurveDocument | null;
  /**
   * The lettering the paint draws in place of filling its primitive, or null for a paint that covers its primitive: the surface takes Color only inside both the primitive and a glyph, the text laid out in the primitive's box. A text paint's primitive is bounded (a Box is the plain choice: its Scale is the box's half-extents, and its z half-extent bounds which side of the part the lettering reaches) and carries no Stroke.
   */
  text?: PalettePaintTextDocument | null;
  /**
   * The lattice the paint repeats on, or null for a paint drawn once; a text paint cannot repeat.
   */
  repeat?: PalettePaintRepeatDocument | null;
  /**
   * The width, in the frame's units (metres in world space), the paint's edge feathers over, centred on the primitive's surface (or the stroke's edge), so a path fades into the ground about it; null or zero for an edge as crisp as the pixel.
   */
  softness?: number | null;
  /**
   * Gets the inks the paint's colour chooses from, or null. The list is owned.
   */
  inks?: (string | null)[] | null;
};

export type PalettePaintDocumentVariant2 = {
  /**
   * The primitive, read as a shape's type: every primitive but a path profile.
   */
  type: SdfSolidPrimitive;
  /**
   * The paint's color, #RRGGBB or a state binding.
   */
  color: string;
  /**
   * The primitive's position (null = the frame's origin).
   */
  position?: DocumentVector3;
  /**
   * The primitive's rotation (null = identity).
   */
  rotation?: DocumentQuaternion;
  /**
   * The primitive's size, as a shape's scale (null = one).
   */
  scale?: DocumentVector3;
  /**
   * The half-width of the band painted about the primitive's surface, in the frame's units; null or zero fills the primitive.
   */
  stroke?: number | null;
  /**
   * The shape whose frame carries the paint, in that shape's local frame as a shape-riding volume is; null paints in the local frame of the shape whose surface it lands on, or world space on a static placement. A static placement draws no parented paint.
   */
  parent?: string | null;
  /**
   * Prism only: the top-to-bottom width ratio.
   */
  taper?: number | null;
  /**
   * Prism only: the cross-section; a path profile is refused.
   */
  profile?: SdfPrismProfile | null;
  /**
   * Prism only: extrude or revolve.
   */
  lift?: SdfLiftNullable | null;
  /**
   * The edge-rounding radius, as a shape's.
   */
  rounding?: number | null;
  /**
   * The cap chamfer radius, as a shape's.
   */
  chamfer?: number | null;
  /**
   * Superellipsoid only: the exponent.
   */
  exponent?: number | null;
  /**
   * Sweep only: the curve, in the frame's units.
   */
  curve?: ShapeCurveDocument | null;
  /**
   * The lettering the paint draws in place of filling its primitive, or null for a paint that covers its primitive: the surface takes Color only inside both the primitive and a glyph, the text laid out in the primitive's box. A text paint's primitive is bounded (a Box is the plain choice: its Scale is the box's half-extents, and its z half-extent bounds which side of the part the lettering reaches) and carries no Stroke.
   */
  text?: PalettePaintTextDocument | null;
  /**
   * The lattice the paint repeats on, or null for a paint drawn once; a text paint cannot repeat.
   */
  repeat?: PalettePaintRepeatDocument | null;
  /**
   * The width, in the frame's units (metres in world space), the paint's edge feathers over, centred on the primitive's surface (or the stroke's edge), so a path fades into the ground about it; null or zero for an edge as crisp as the pixel.
   */
  softness?: number | null;
  /**
   * Gets the inks the paint's colour chooses from, or null. The list is owned.
   */
  inks?: string[] | null;
};

/**
 * The lattice a paint repeats on (Repeat): its primitive is drawn once a cell about the cell's centre, and each cell's colour varies between the paint's color and Tone by a hash of the cell, so a floor reads as tiles with joints between them (a box a joint smaller than the cell over the slot's joint colour) and a wall as blocks. It colours the surface alone.
 */
export type PalettePaintRepeatDocument = {
  /**
   * The period along each axis of the paint's frame, in its units; zero for an axis the paint does not repeat along.
   */
  cell: DocumentVector3;
  /**
   * The colour the cells vary toward, #RRGGBB or a state binding; null for cells all in the paint's colour.
   */
  tone?: string | null;
  /**
   * The seed of the cells' hash.
   */
  seed?: number;
};

/**
 * The lettering a text paint draws (Text): text laid out in the paint's box, on its local XY plane (+X the advance, +Y the ascent), and drawn as the paint's colour on every surface of the slot the box holds, projected along local Z. It is colour at the hit, lit as the surface is, and its glyphs come from the world's text font catalog each frame, so a placeholder's cell changing rewrites the lettering with no new program and no bake. The block is placed across the box's width by Align and on its height by Anchor.
 */
export type PalettePaintTextDocument = {
  /**
   * The text: literal characters and {state.<row>[.<key>]} placeholders, each replaced by its cell's value (an Int, Fixed, Bool or Text row; an absent cell reads empty). A line feed breaks a line. With Markup, the substituted text is read as BBCode-style effect tags ([color=#C0392B]…[/color], [caret at=3]…[/caret], [shake]…[/shake]), so a cell can supply a tag's name or a parameter's value.
   */
  template: string;
  /**
   * The height of one em, in the paint frame's units; finite and positive.
   */
  emHeight: number;
  /**
   * The world text catalog font name; null selects that catalog's default font.
   */
  font?: string | null;
  /**
   * left, center or right: where the block sits across the box, and how its lines sit against its widest (null = center).
   */
  align?: string | null;
  /**
   * Extra advance after every glyph, in em units (null = 0; negative tightens).
   */
  tracking?: number | null;
  /**
   * A multiplier on the font's line height for the baseline step between lines (null = 1).
   */
  lineSpacing?: number | null;
  /**
   * Whether lines wrap at the box's width, greedily at word boundaries; otherwise only a line feed breaks a line.
   */
  wrap?: boolean;
  /**
   * Whether a block wider or taller than the box shrinks, uniformly, to fit it; otherwise the box clips it.
   */
  fit?: boolean;
  /**
   * Whether the substituted text is read as effect markup.
   */
  markup?: boolean;
  /**
   * The length, in the paint frame's units, of one unit of a markup effect's amplitude (a shake's or wave's travel, a caret's lift); null = a thirty-second of EmHeight.
   */
  effectUnit?: number | null;
  /**
   * Which line of the block stands on the box's middle, one of AnchorNames (capMiddle centres a line of capitals on it); null centres the whole laid-out block, its ascent to its descent.
   */
  anchor?: string | null;
  /**
   * Whether the substituted text is math: each line is math markup (MathMarkup) or a directive that brings in one of the engine's own field formulas (@formula shape:Sphere), gives a term a live value or highlights one (the World's WorldMathText). A math text is set from the box's top-left corner, a line wider than the box set smaller to fit it; Fit, Wrap, Markup, Align and Anchor do not apply to it.
   */
  math?: boolean;
  /**
   * How far a math text is scrolled: a template like Template that resolves to a number, the share of the text's height past the box's that is moved up out of the box, clamped to 0..1 (null = 0). The box clips what scrolls out.
   */
  scroll?: string | null;
  /**
   * For a math text, whether every line stands exactly one line step below the last, so its lines fall on a pointer region's rows; otherwise a line taller than the step (a fraction) pushes the next one down.
   */
  pitch?: boolean;
};

/**
 * One to four radial paint stops with optional angular modulation.
 */
export type PaletteRadialPaintDocument = {
  softness?: number;
  modulationAmplitude?: number;
  modulationFrequency?: number;
  seed?: number;
  /**
   * Gets the one to four radial stops, each an ascending radius and the colour it ramps to. The list is owned.
   */
  stops: (PaletteRadialStopDocument | null)[];
};

export type PaletteRadialPaintDocumentVariant2 = {
  softness?: number;
  modulationAmplitude?: number;
  modulationFrequency?: number;
  seed?: number;
  /**
   * Gets the one to four radial stops, each an ascending radius and the colour it ramps to. The list is owned.
   */
  stops: PaletteRadialStopDocument[];
};

/**
 * One ascending radial ramp stop.
 */
export type PaletteRadialStopDocument = {
  radius: number;
  color: string;
};

/**
 * One ascending coverage threshold and the surface it reveals.
 */
export type PaletteRevealDocument = {
  threshold: number;
  surface: PaletteSurfaceDocumentNonNullable;
};

/**
 * One look a PaletteStyleSelectDocument chooses: the slot's shade style and its shade program while the case is selected. A case that leaves either out shades the slot without it: no style of its own (the world's default style) and no program of its own (the world's render.shade).
 */
export type PaletteStyleCaseDocument = {
  /**
   * The case's style (ShadeStyleDocument), or null for none.
   */
  styled?: ShadeStyleDocument | null;
  /**
   * The case's program, or null for none.
   */
  shade?: ShadeReference;
};

/**
 * A palette slot's look chosen live by a state cell (StyleSelect): the cell's whole-number value, an enum member's ordinal or an integer, names the case the slot shades with, so a command that writes the cell swaps the slot's look as a binding layout or a camera case is swapped. A value with no case shades the slot with its own Styled and Shade. Every case's program is declared by the document, so it is compiled and specialized before a swap; a swap changes only the material's style rows and program reference, never its geometry, so it bakes nothing. Presentation only.
 */
export type PaletteStyleSelectDocument = {
  /**
   * The state.<row>[.<key>] binding naming the cell.
   */
  state: string;
  /**
   * Gets the looks, the first for the value zero (PaletteStyleCaseDocument). The list is owned.
   */
  cases: (PaletteStyleCaseDocument | null)[];
};

export type PaletteStyleSelectDocumentVariant2 = {
  /**
   * The state.<row>[.<key>] binding naming the cell.
   */
  state: string;
  /**
   * Gets the looks, the first for the value zero (PaletteStyleCaseDocument). The list is owned.
   */
  cases: PaletteStyleCaseDocument[];
};

/**
 * An authored surface tint and reflectance.
 */
export type PaletteSurfaceDocument = {
  color: string;
  roughness: number;
  metal: number;
};

/**
 * An authored surface tint and reflectance.
 */
export type PaletteSurfaceDocumentNonNullable = {
  color: string;
  roughness: number;
  metal: number;
};

/**
 * Generic weathering coverage and explicitly authored reveal/deposit surfaces. The pattern's character is authored here too: octaves (1 or 2) sets how many lattice octaves the mask sums, octaveRatio the second octave's frequency multiple, octaveGain its weight relative to the first (the sum is normalised, so the mask keeps one octave's spread), and turn a rotation of the lattice off the pattern axes. A weathering that says none of them reads one unturned octave.
 */
export type PaletteWeatheringDocument = {
  edge?: number;
  lines?: number;
  settle?: number;
  reach?: number;
  seed?: number;
  scale?: number;
  floor?: number;
  lane?: number | string;
  deposit?: PaletteSurfaceDocument | null;
  noise?: number;
  patternScale?: DocumentVector3;
  softness?: number;
  octaves?: number;
  octaveRatio?: number;
  octaveGain?: number;
  turn?: DocumentQuaternion;
  /**
   * Gets the surfaces the coverage reveals, each at an ascending threshold. The list is owned.
   */
  under?: (PaletteRevealDocument | null)[] | null;
};

export type PaletteWeatheringDocumentVariant2 = {
  edge?: number;
  lines?: number;
  settle?: number;
  reach?: number;
  seed?: number;
  scale?: number;
  floor?: number;
  lane?: number | string;
  deposit?: PaletteSurfaceDocument | null;
  noise?: number;
  patternScale?: DocumentVector3;
  softness?: number;
  octaves?: number;
  octaveRatio?: number;
  octaveGain?: number;
  turn?: DocumentQuaternion;
  /**
   * Gets the surfaces the coverage reveals, each at an ascending threshold. The list is owned.
   */
  under?: PaletteRevealDocument[] | null;
};

/**
 * The closed pattern vocabulary over a row's cell values, matched against the whole word. Complement and intersection are first-class, so "no two adjacent kings" and "holds a 2 and a 5" are single patterns rather than rule arithmetic.
 */
export type PatternNode = PatternNodeSymbol | PatternNodeAnySymbol | PatternNodeExcept | PatternNodeNothing | PatternNodeNone | PatternNodeSequence | PatternNodeChoice | PatternNodeBoth | PatternNodeComplement | PatternNodeOptional | PatternNodeStar | PatternNodePlus | PatternNodeRepeat | null;

/**
 * One token of any value, named symbols and the unnamed remainder alike.
 */
export type PatternNodeAnySymbol = {
  $type?: "any";
};

/**
 * Every item at once: the word is in each item's language.
 */
export type PatternNodeBoth = {
  $type?: "all";
  items: PatternNodeList;
};

/**
 * Any one of the items.
 */
export type PatternNodeChoice = {
  $type?: "choice";
  items: PatternNodeList;
};

/**
 * Every word the item does not match.
 */
export type PatternNodeComplement = {
  $type?: "not";
  item: PatternNode;
};

/**
 * One token whose value falls outside the named symbol.
 */
export type PatternNodeExcept = {
  $type?: "except";
  name: string;
};

export type PatternNodeList = (PatternNodeNullable | null)[];

export type PatternNodeListNonNullable = (PatternNodeNullable | null)[];

/**
 * The empty language: no word at all, the zero of choice and the annihilator of sequence.
 */
export type PatternNodeNone = {
  $type?: "none";
};

/**
 * The empty word.
 */
export type PatternNodeNothing = {
  $type?: "empty";
};

/**
 * The closed pattern vocabulary over a row's cell values, matched against the whole word. Complement and intersection are first-class, so "no two adjacent kings" and "holds a 2 and a 5" are single patterns rather than rule arithmetic.
 */
export type PatternNodeNullable = PatternNodeSymbol | PatternNodeAnySymbol | PatternNodeExcept | PatternNodeNothing | PatternNodeNone | PatternNodeSequence | PatternNodeChoice | PatternNodeBoth | PatternNodeComplement | PatternNodeOptional | PatternNodeStar | PatternNodePlus | PatternNodeRepeat | null;

/**
 * The item or nothing.
 */
export type PatternNodeOptional = {
  $type?: "optional";
  item: PatternNode;
};

/**
 * The item one or more times.
 */
export type PatternNodePlus = {
  $type?: "plus";
  item: PatternNode;
};

/**
 * The item between Min and Max times.
 */
export type PatternNodeRepeat = {
  $type?: "repeat";
  item: PatternNode;
  min: number;
  max: number;
};

/**
 * The items matched one after another.
 */
export type PatternNodeSequence = {
  $type?: "sequence";
  items: PatternNodeListNonNullable;
};

/**
 * The item zero or more times.
 */
export type PatternNodeStar = {
  $type?: "star";
  item: PatternNode;
};

/**
 * One token whose value falls in the named symbol.
 */
export type PatternNodeSymbol = {
  $type?: "symbol";
  name: string;
};

export type PatternRow = {
  /**
   * The pattern name a rule references.
   */
  name: CellName;
  /**
   * The numeric kind of the values the word is read from: Int or Fixed.
   */
  kind: CellKindNonNullable;
  /**
   * The alphabet, 1..MaxSymbols named value ranges.
   */
  symbols: (PatternSymbol | null)[];
  /**
   * The language.
   */
  pattern: PatternNode;
  /**
   * For a zone source, the keyed row (over the zone's token domain) whose cell values form the word, in pile order; null reads the source row's own cell values.
   */
  attribute?: string | null;
  /**
   * The machine-state budget the compile refuses past, 1..MaxStates.
   */
  maxStates?: number;
  /**
   * For a zone source, an expression in the pattern's kind evaluated once per token in pile order, where a state token keyed $token reads that token's cell of a row keyed over the zone's token domain: the word over a tuple of attributes (suit * 16 + rank) rather than one. Exclusive with Attribute.
   */
  value?: ExpressionProgramNonNullable2;
};

export type PatternSymbol = {
  /**
   * The symbol name a pattern node references.
   */
  name: CellName;
  /**
   * The least value the symbol accepts.
   */
  min: number;
  /**
   * The greatest value the symbol accepts.
   */
  max: number;
};

export type PresentMode = "Vsync" | "Mailbox" | "Immediate" | "Adaptive";

export type Principal = string;

export type QualityTier = "low" | "medium" | "high";

export type RuleCostCalibration = {
  /**
   * Picoseconds per setup unit: one key a sweep snapshots, or one distance test an interaction charges before its evaluations.
   */
  setup: number;
  /**
   * Picoseconds per binding judged, beyond the units its gate prices.
   */
  binding: number;
  /**
   * Picoseconds per check unit: an operand read, an operation or a comparison of a gate or local.
   */
  check: number;
  /**
   * Picoseconds per firing, beyond the units its effects price.
   */
  firing: number;
  /**
   * Picoseconds per door an effect charges (Doors): an arena cell write, an effect arm's dispatch.
   */
  door: number;
  /**
   * Picoseconds per effect unit that is not a door: a source's operand reads and operations, a transform's element moves, the host's commit work.
   */
  effect: number;
  /**
   * Picoseconds per unit of the host's own passes beside the rules that run no program (Units): a slot a decision's perception image visits as it freezes, and each unit its neighbourhood's rebuild spends keying, sorting and grouping points. Measured by puck bench rules' host leg. A host pass that evaluates a program (a flock affinity) runs on the rule evaluator and is priced at Binding and Check.
   */
  host: number;
  /**
   * Picoseconds per arena growth unit: copying, clearing and re-addressing a changed row's cells, or taking the change back, measured against the work the storage performed (ReservationWorkCharged) and applied to the price admission charges (Price), which bounds that work.
   */
  growth: number;
  /**
   * What measured these figures (the device, the build's version and commit, the date), as the bench wrote it; absent for figures an author wrote by hand.
   */
  build?: string | null;
};

export type RuleGroupDeclaration = {
  /**
   * The group's stable name — unique within the section, and never a rule's name.
   */
  name: CellName;
  /**
   * Fixpoint or staged.
   */
  shape: RuleGroupShape;
  /**
   * The members, in authored order; for a staged group this is the step sequence, and the last step is terminal.
   */
  steps: (RuleGroupStep | null)[];
  /**
   * The pass ceiling a fixpoint group breaches into a counted refusal, or null for DefaultPasses.
   */
  passes?: number | null;
  /**
   * The gate that arms the group, or null for always.
   */
  trigger?: ActionPredicateNullable2 | null;
  /**
   * The retained turn rows and depth, or null when the group has no undo history.
   */
  undo?: RuleGroupUndo | null;
};

export type RuleGroupShape = "Fixpoint" | "Staged";

export type RuleGroupStep = {
  /**
   * The member rule's name.
   */
  rule: CellName;
  /**
   * What a refusal does to the cursor.
   */
  onRefusal?: RuleGroupStepPolicy;
};

export type RuleGroupStepPolicy = "Stall" | "Skip";

export type RuleGroupUndo = {
  rows: CellName[];
  depth: number;
};

export type RuleLocal = {
  /**
   * The local's name — the token after LocalPrefix.
   */
  name: CellName;
  /**
   * The postfix expression whose evaluated result the local holds.
   */
  expression: ExpressionProgramNonNullable2;
  /**
   * The value's cell kind, Int or Fixed, or null for the kind the rule compiler infers: Int when the expression compiles as one, otherwise Fixed. A comparison or sign may consume Fixed operands yet leave an Int result, which is the inferred binding kind.
   */
  kind?: CellKind | null;
};

export type RulePoolIteration = {
  /**
   * The declared pool to visit.
   */
  pool: StateChannelRefNonNullable;
  /**
   * The instance name available to the rule's locals, gate, and effects.
   */
  binding: CellName;
};

export type SafeName = string;

export type SdfAmbientOcclusion = {
  /**
   * The maximum search radius in world units.
   */
  radius?: number;
  /**
   * The exponential visibility falloff per unit of measured obscurance.
   */
  strength?: number;
  /**
   * The largest search radius as a fraction of the distance to the surface. Zero leaves the world-space radius unchanged.
   */
  distanceShare?: number;
};

export type SdfAxis = "X" | "Y" | "Z";

export type SdfBlendOp = "Union" | "SmoothUnion" | "Subtraction" | "Intersection" | "Xor" | "SmoothIntersection" | "SmoothSubtraction" | "ChamferUnion" | "ChamferIntersection" | "ChamferSubtraction" | "GrooveUnion" | "PipeUnion" | "Morph" | "GrooveSubtraction" | "PipeSubtraction" | "StairsUnion" | "StairsSubtraction" | "CubicSmoothUnion" | "CubicSmoothIntersection" | "CubicSmoothSubtraction" | "CircularSmoothUnion" | "CircularSmoothIntersection" | "CircularSmoothSubtraction" | "RoundUnion" | "RoundIntersection" | "RoundSubtraction" | "StairsIntersection" | "GrooveIntersection" | "PipeIntersection" | "SquareUnion" | "SquareSubtraction" | "VeeUnion" | "VeeSubtraction" | "Tube";

/**
 * The feature measure a cellular pattern reads.
 */
export type SdfCellMode = "F1" | "F2MinusF1" | "Border";

export type SdfExposureMode = "Manual" | "Auto";

export type SdfFlowFrame = "Object" | "World";

export type SdfIndirectTier = "Off" | "Medium" | "High";

/**
 * How a 2D-primitive family shape (RoundedRectangle, RegularPolygon, Star, Trapezoid, Ellipse, ChamferedRectangle) is lifted from its 2D signed-distance field into a 3D solid. The kernels read each member as SDF_LIFT_* from the generated sdf-isa.hlsli; the mode is packed into the shape instruction's Data1.y and decoded as > 0.5.
 */
export type SdfLift = "Revolve" | "Extrude";

export type SdfLiftNullable = "Revolve" | "Extrude";

export type SdfNoiseFlavor = "White" | "Blue" | "Gaussian";

export type SdfOccluderFit = "Auto" | "Sphere" | "Capsule" | "Box";

/**
 * The particles one view draws on a device: how many its emitters may generate together, and how fine the light they add is.
 */
export type SdfParticleQuality = {
  /**
   * The most particles the view's emitters generate together, shared out by need, from MinBudget through MaxParticles.
   */
  budget?: number;
  /**
   * The output pixels a texel of the particles' light spans along each side: 1 draws a particle as thin as a pixel at four times the buffer and its atomics, 2 draws it at least two pixels wide.
   */
  lightTexel?: number;
};

/**
 * A continuous contour. Filled contours close implicitly; stroked contours remain open unless Closed.
 */
export type SdfPathContour = {
  start: [number, number];
  closed?: boolean;
  /**
   * Gets the contour's segments in order, each ending where the next begins. The list is owned.
   */
  segments: SdfPathSegment[];
};

/**
 * A continuous contour. Filled contours close implicitly; stroked contours remain open unless Closed.
 */
export type SdfPathContourNullable = {
  start: [number, number];
  closed?: boolean;
  /**
   * Gets the contour's segments in order, each ending where the next begins. The list is owned.
   */
  segments: (SdfPathSegmentNullable | null)[];
};

/**
 * A bounded presentation profile. Filled contours use even/odd fill, including holes. Curves are flattened once at composition, with a local-space geometric error at most Tolerance (apart from floating-point rounding). Strokes approximate the union of disks along the curve, including their varying radius, to the same tolerance. The emitted polygon/rounded-segment field is 1-Lipschitz; no margin moves its zero surface. At most 128 edges are emitted; exceeding that budget refuses instead of silently relaxing the requested tolerance.
 */
export type SdfPathProfile = {
  tolerance?: number;
  stroke?: SdfPathStroke | null;
  shear?: SdfPathShear | null;
  /**
   * Gets the profile's contours, filled with even/odd fill. The list is owned, since Compile caches its edges by the profile.
   */
  contours: SdfPathContour[];
};

/**
 * A bounded presentation profile. Filled contours use even/odd fill, including holes. Curves are flattened once at composition, with a local-space geometric error at most Tolerance (apart from floating-point rounding). Strokes approximate the union of disks along the curve, including their varying radius, to the same tolerance. The emitted polygon/rounded-segment field is 1-Lipschitz; no margin moves its zero surface. At most 128 edges are emitted; exceeding that budget refuses instead of silently relaxing the requested tolerance.
 */
export type SdfPathProfileNullable = {
  tolerance?: number;
  stroke?: SdfPathStroke | null;
  shear?: SdfPathShear | null;
  /**
   * Gets the profile's contours, filled with even/odd fill. The list is owned, since Compile caches its edges by the profile.
   */
  contours: (SdfPathContourNullable | null)[];
};

/**
 * A line, quadratic/cubic Bezier, or circular arc ending at End. An arc uses ArcCenter and Clockwise; Beziers use Control and optionally Control2. Controls are in the profile's local XY frame.
 */
export type SdfPathSegment = {
  end: [number, number];
  control?: [number, number];
  control2?: [number, number];
  arcCenter?: [number, number];
  clockwise?: boolean;
};

/**
 * A line, quadratic/cubic Bezier, or circular arc ending at End. An arc uses ArcCenter and Clockwise; Beziers use Control and optionally Control2. Controls are in the profile's local XY frame.
 */
export type SdfPathSegmentNullable = {
  end: [number, number];
  control?: [number, number];
  control2?: [number, number];
  arcCenter?: [number, number];
  clockwise?: boolean;
};

/**
 * Boundary deformation: target += Offset + Linear*d + Quadratic*d² + Cubic*d³, with the other coordinate clamped to [From, To] as d. Target is 0 (X) or 1 (Y). Filled paths only; included in the subdivision error bound, so clamped polynomial bends can shape an outline without a runtime warp.
 */
export type SdfPathShear = {
  linear: number;
  quadratic?: number;
  cubic?: number;
  offset?: number;
  from?: number;
  to?: number;
  target?: number;
};

/**
 * Round-ended stroke radii. Smooth interpolates with smoothstep over [From, To]; otherwise interpolation is linear over that interval. Parameterization gives every authored segment an equal part of [0, 1].
 */
export type SdfPathStroke = {
  radiusStart: number;
  radiusEnd: number;
  smooth?: boolean;
  from?: number;
  to?: number;
};

export type SdfPlane = "XZ" | "XY" | "YZ";

/**
 * Authored profile controls for a solid prism. The profile is extruded along local Z.
 */
export type SdfPrismProfile = {
  /**
   * The profile family.
   */
  kind: SdfPrismProfileKind;
  /**
   * A fraction in [0, 1]: the profile's smaller half-extent for RoundedRectangle's corner radius or ChamferedRectangle's chamfer radius; the scaled polygon's conservative inradius (ConvexPolygonInradius) for Convex's uniform corner rounding, also clamped to the extrusion half-depth when extruded.
   */
  cornerRadius?: number;
  /**
   * Polygon side count, from 3 through 32.
   */
  sides?: number;
  /**
   * Required only for Path; its points are normalized profile coordinates.
   */
  path?: SdfPathProfile | null;
  /**
   * Gets, for Convex only, 3 to MaxConvexVertices local XY points, clockwise (X right, Y up — each turn's 2D cross product of consecutive edges strictly negative), no coincident or collinear vertices, and convex. Ignored by every other kind. The list is owned.
   */
  vertices?: [number, number][] | null;
};

/**
 * The cross-section of a prism, in its local XY plane.
 */
export type SdfPrismProfileKind = "Trapezoid" | "RoundedRectangle" | "Polygon" | "Ellipse" | "ChamferedRectangle" | "Convex" | "Path";

/**
 * Authored profile controls for a solid prism. The profile is extruded along local Z.
 */
export type SdfPrismProfileNullable = {
  /**
   * The profile family.
   */
  kind: SdfPrismProfileKind;
  /**
   * A fraction in [0, 1]: the profile's smaller half-extent for RoundedRectangle's corner radius or ChamferedRectangle's chamfer radius; the scaled polygon's conservative inradius (ConvexPolygonInradius) for Convex's uniform corner rounding, also clamped to the extrusion half-depth when extruded.
   */
  cornerRadius?: number;
  /**
   * Polygon side count, from 3 through 32.
   */
  sides?: number;
  /**
   * Required only for Path; its points are normalized profile coordinates.
   */
  path?: SdfPathProfileNullable | null;
  /**
   * Gets, for Convex only, 3 to MaxConvexVertices local XY points, clockwise (X right, Y up — each turn's 2D cross product of consecutive edges strictly negative), no coincident or collinear vertices, and convex. Ignored by every other kind. The list is owned.
   */
  vertices?: [number, number][] | null;
};

/**
 * A device's residency-parking timings: how long an unobserved world keeps its GPU tables when the pool is pressed or sight lets it go, how long an unobserved world keeps them while the pool fits, how long a parked world keeps its measured lighting, and how long a waking world holds its views' prior images while its lighting republishes and meshes land. Every member is in seconds and optional; zero disables that timer, so the neutral engine default (None) neither parks on a timer, drops parked lighting on a timer nor freezes a waking view.
 */
export type SdfResidencyParking = {
  /**
   * The seconds a residency must go unobserved before it parks while the device's pool stands past its limit or presentation sight has let it go; zero disables pressed and sight-let-go parking.
   */
  pressedSeconds?: number;
  /**
   * The seconds a residency must go unobserved before it parks while the device's pool fits its limit; zero disables idle parking.
   */
  idleSeconds?: number;
  /**
   * The seconds a parked residency keeps its measured lighting before giving it back, and the seconds an idle sky-layer consumer stands before retiring; zero keeps both until release.
   */
  forgetLightingSeconds?: number;
  /**
   * The longest a woken residency withholds its views while its lighting republishes and meshes land, in seconds; zero renders immediately.
   */
  wakeHoldSeconds?: number;
};

/**
 * A device's screen-space reflections: how finely a temporal view traces its glossy surfaces' mirror rays through its own picture and how far each may march. A view without them reflects the irradiance volume alone.
 */
export type SdfScreenReflections = {
  /**
   * The edge, in render pixels, of the square one mirror ray serves: 1 traces every glossy pixel, 2 one pixel of each 2 by 2 block a frame, the block's pixels taking turns and each pixel blending the rays of the blocks about it that stand on its surface.
   */
  cell?: number;
  /**
   * The most reads of the reflection's depth pyramid one ray's march takes, from 1 through MaxSteps: a ray past its budget answers with the irradiance volume.
   */
  steps?: number;
};

/**
 * The source-level expression graph serialized in a material. Admission always compiles it afresh.
 */
export type SdfShadeDefinition = {
  name: string;
  parameters: SdfShadeParameter[];
  outputs: SdfShadeOutput[];
  values?: SdfShadeValue[] | null;
};

export type SdfShadeDefinitionVariant2 = {
  name: string;
  parameters: (SdfShadeParameter | null)[];
  outputs: (SdfShadeOutput | null)[];
  values?: (SdfShadeValue | null)[] | null;
};

/**
 * An expression supplied to shade admission, never executable words. The compiler validates every field.
 */
export type SdfShadeExpression = {
  /**
   * An op-table spelling, or constant, parameter, or input.
   */
  op: string;
  arguments?: SdfShadeExpressionList | null;
  /**
   * A stamp member or runtime parameter name.
   */
  name?: string | null;
  /**
   * The type of a literal, validated against its bits.
   */
  type?: SdfShadeType;
  /**
   * 32-bit literal components; integer components are never float converted.
   */
  bits?: Int32List | null;
  /**
   * The structural descriptor of a shape operation.
   */
  shape?: SdfShadeShape | null;
};

export type SdfShadeExpressionList = SdfShadeExpression[];

export type SdfShadeExpressionListNullable = (SdfShadeExpressionNullable | null)[];

/**
 * An expression supplied to shade admission, never executable words. The compiler validates every field.
 */
export type SdfShadeExpressionNonNullable = {
  /**
   * An op-table spelling, or constant, parameter, or input.
   */
  op: string;
  /**
   * The expression's operands.
   */
  arguments?: SdfShadeExpressionList | null;
  /**
   * A stamp member or runtime parameter name.
   */
  name?: string | null;
  /**
   * The type of a literal, validated against its bits.
   */
  type?: SdfShadeType;
  /**
   * 32-bit literal components; integer components are never float converted.
   */
  bits?: Int32List | null;
  /**
   * The structural descriptor of a shape operation.
   */
  shape?: SdfShadeShape | null;
};

/**
 * An expression supplied to shade admission, never executable words. The compiler validates every field.
 */
export type SdfShadeExpressionNullable = {
  /**
   * An op-table spelling, or constant, parameter, or input.
   */
  op: string;
  arguments?: SdfShadeExpressionListNullable | null;
  /**
   * A stamp member or runtime parameter name.
   */
  name?: string | null;
  /**
   * The type of a literal, validated against its bits.
   */
  type?: SdfShadeType;
  /**
   * 32-bit literal components; integer components are never float converted.
   */
  bits?: Int32List | null;
  /**
   * The structural descriptor of a shape operation.
   */
  shape?: SdfShadeShapeNullable | null;
};

/**
 * An output expression; omitted outputs retain the stage's default.
 */
export type SdfShadeOutput = {
  phase: SdfShadePhase;
  name: string;
  value: SdfShadeExpressionNonNullable;
};

export type SdfShadeOverride = "Wrap" | "Replace";

/**
 * A runtime slot's type and initial data. Names bind source references and do not enter program identity.
 */
export type SdfShadeParameter = {
  name: string;
  type: SdfShadeType;
  bits: number[];
};

/**
 * The entry points of a presentation program: a material's, in the order a pixel runs them (the surface, each light of its walk, the composition of the lit colour, then the ink drawn over it), and a particle emitter's (the light one generated particle returns, which the particle pass spreads along its streak).
 */
export type SdfShadePhase = "Surface" | "Light" | "Compose" | "Ink" | "Particle";

/**
 * A structural shape descriptor. Compilation uses the existing solid/paint emission and admission.
 */
export type SdfShadeShape = {
  type: SdfSolidPrimitive;
  x?: number;
  y?: number;
  z?: number;
  taper?: number;
  profile?: SdfPrismProfile | null;
  lift?: SdfLift;
  rounding?: number;
  chamfer?: number;
  exponent?: number;
  curve?: SdfSweepParameters | null;
};

/**
 * A structural shape descriptor. Compilation uses the existing solid/paint emission and admission.
 */
export type SdfShadeShapeNullable = {
  type: SdfSolidPrimitive;
  x?: number;
  y?: number;
  z?: number;
  taper?: number;
  profile?: SdfPrismProfileNullable | null;
  lift?: SdfLift;
  rounding?: number;
  chamfer?: number;
  exponent?: number;
  curve?: SdfSweepParameters | null;
};

/**
 * The scalar kind and width of a shade register; there are no implicit integer conversions.
 */
export type SdfShadeType = "Float" | "Float2" | "Float3" | "Float4" | "UInt" | "UInt3";

/**
 * A dependency-ordered value in the canonical document. Reads may name only earlier values of this phase.
 */
export type SdfShadeValue = {
  phase: SdfShadePhase;
  name: string;
  value: SdfShadeExpressionNonNullable;
};

/**
 * The solid primitive vocabulary — the shapes carrying a unit-size law (SdfSolidGeometry), a finite local bound, and one rigid-copy spelling every consumer reads the same way: the renderer emitting a program, the contact field evaluating one, and an analytic collider compiler reading world-axis extents off it.
 */
export type SdfSolidPrimitive = "Sphere" | "Box" | "Torus" | "Cylinder" | "Capsule" | "Ellipsoid" | "RoundCone" | "Plane" | "Cone" | "Prism" | "Superellipsoid" | "Sweep";

/**
 * A placement program as a document carries it: shade-IR expressions over SpatialInputs, which SdfSpatialProgram compiles for the fixed-point spatial evaluator.
 */
export type SdfSpatialDefinition = {
  /**
   * The program's label, excluded from what it computes.
   */
  name: string;
  /**
   * The assigned outputs; an omitted output keeps the placement's own rule.
   */
  outputs: (SdfSpatialOutput | null)[];
};

/**
 * One named output of a SdfSpatialDefinition.
 */
export type SdfSpatialOutput = {
  /**
   * The output's name: density, scale, yaw, tilt, variant, materialOffset or offset.
   */
  name: string;
  /**
   * The expression computing it, in the shade IR over the spatial inputs.
   */
  value: SdfShadeExpressionNonNullable;
};

/**
 * The surface and glass shading sample rates and tap budgets: the square of render pixels one ambient-occlusion or shadow-penumbra evaluation serves, the taps each evaluation reads, the tightest filter radius a contact shadow hardens to, and the background samples a frosted glass interface blends across its blur circle.
 */
export type SdfSurfaceQuality = {
  /**
   * The edge, in render pixels, of the square cell one ambient-occlusion evaluation serves (1, 2 or 4).
   */
  aoRate?: number;
  /**
   * The depth-pyramid rays each ambient-occlusion evaluation marches, from MinAoSamples through MaxAoSamples.
   */
  aoSamples?: number;
  /**
   * The edge, in render pixels, of the square cell one shadow blocker search serves (1, 2 or 4).
   */
  shadowSearchRate?: number;
  /**
   * The shadow-map samples each blocker search reads, from MinShadowTaps through MaxShadowTaps.
   */
  shadowSearchTaps?: number;
  /**
   * The most percentage-closer filter taps a wide penumbra pixel reads, from MinShadowTaps through MaxShadowTaps; narrower penumbrae take fewer.
   */
  shadowFilterTaps?: number;
  /**
   * The tightest filter radius, in shadow texels, a contact shadow edge hardens to, within [MinContactTexels, MaxContactTexels].
   */
  shadowContactTexels?: number;
  /**
   * The most background samples a frosted glass interface blends across its blur circle, from 1 through MaxGlassFrostTaps.
   */
  glassFrostTaps?: number;
};

export type SdfSweepParameters = {
  /**
   * The curve's first control point, in creation units.
   */
  a?: [number, number, number];
  /**
   * The curve's middle control point.
   */
  b?: [number, number, number];
  /**
   * The curve's last control point.
   */
  c?: [number, number, number];
  /**
   * The sweep radius at t = 0.
   */
  radiusStart?: number;
  /**
   * The sweep radius at t = 1.
   */
  radiusEnd?: number;
  /**
   * The mid-span radius bulge amplitude.
   */
  bulge?: number;
  /**
   * The strand count, 1..MaxSweepStrands.
   */
  strands?: number;
  /**
   * The strand orbit rate, in turns along the curve.
   */
  twist?: number;
  /**
   * The strand orbit radius, in creation units.
   */
  strandOffset?: number;
};

/**
 * How far a view's picture may stand from its reference, the image the view converges to when no decision trades accuracy for work. Every member is in the display's own units, so one authored value means the same on every device, at every window size and through every nested view: a tolerance is what the display may show wrong, never a count of samples, taps or texels. Each decision that draws a coarser mesh, shades fewer samples or shows an earlier frame's shading is admitted against its member, and the readings the members derive are the only place those decisions take a number from. The members scale together (Scaled), so a device that cannot afford a look's tolerances runs them all a share coarser and keeps the look's balance. Zero in every member is the reference itself. Presentation only.
 */
export type SdfTolerance = {
  /**
   * The display pixels a drawn surface may sit from the surface its field describes: a mesh is baked at the coarsest cell under this at its nearest viewer, never finer than BoundPixels, and drawn at the coarsest level whose measured error projects to at most twice it.
   */
  form?: number;
  /**
   * The display pixels a shading edge (a silhouette, a line, a band of a cel look, a contact shadow) may sit from its place: a view shades one sample to every two of these along each axis and reconstructs the rest over time.
   */
  edges?: number;
  /**
   * The display pixels across which a smooth light term may be shared: an ambient-occlusion evaluation, a penumbra's blocker search and a glossy reflection's ray each serve a square cell twice this on a side.
   */
  light?: number;
  /**
   * The frames a pixel whose inputs stand may show shading gathered on an earlier frame.
   */
  lag?: number;
  /**
   * Gets the share of a display's rows a draw's detail is chosen for: one at BoundPixels, half at a pixel, so a level's error and a tier's cell are weighed against a display that many rows tall. Positive infinity at zero, where every draw takes its mesh's own triangles.
   */
  detailRows?: number;
  /**
   * Gets the share of a display's rows a bake's demand is measured for: DetailRows, at most one, since no view resolves a cell under BoundPixels and none is baked for one.
   */
  bakeRows?: number;
  /**
   * Gets the fraction of the display's width and height a view shades at most: one sample to every two Edges along each axis, never more than one a pixel.
   */
  grid?: number;
  /**
   * Gets the edge, in render pixels, of the square cell one evaluation of a smooth light term serves: the largest of 1, 2 and 4 within twice Light.
   */
  lightCell?: number;
  /**
   * Gets the frames from one shading of a held tile to the next: HoldInterval once Lag reaches it, otherwise one, which shades every tile on every frame.
   */
  holdFrames?: number;
};

/**
 * How often a temporal view that shades in bins shades the parts of its image whose inputs hold still. The view decides each 8 by 8 tile of its render extent together. A tile shades on every frame while anything its shading reads has changed since its pixels' history was gathered: a draw it shows moved, its light changed past LightChange, it shows a picture that changes by itself, glass looks through it, or its history is still gathering. Any other tile holds: it shades whole on one frame in Interval, and between those frames its pixels show the history they gathered, which is the picture shading every frame converges to. While the view moves, a tile holds only where every pixel's history, reprojected, still shows the pixel's surface and stays within Detail and Lobe; at their defaults a moving view shades every tile.
 */
export type SdfViewsRate = {
  /**
   * The frames from one shading of a held tile to the next: 1, which shades every tile on every frame, or 4.
   */
  interval?: number;
  /**
   * The relative change of a pixel's light between two samples of one jitter phase past which its history restarts, so its tile shades on every frame until the history is whole again; from 0 to 1. A view whose interval is 1 restarts at the reciprocal of the jitter period instead.
   */
  lightChange?: number;
  /**
   * While the view moves, the most contrast a pixel's neighbourhood may show and the pixel still be carried: the range of the brightness of the samples about it over their sum, from 0 to 1. A carried pixel shows its reprojected history without a sample of its own, so what it can lose is the detail about it. Zero, the default, carries no pixel: a moving view shades every tile.
   */
  detail?: number;
  /**
   * While the view moves, the most of a material's narrowest specular lobe the eye may cross over the interval and a pixel of it still be carried: the eye's travel across the pixel's ray, as an angle at the pixel's surface in radians, over the lobe's roughness; zero or more. Zero, the default, carries a pixel only while the eye stands where it stood, as it does when the view only turns.
   */
  lobe?: number;
};

/**
 * The 17 wallpaper symmetry groups, in IUC order. P1–P4G tile a square/rectangular lattice; P3 and up tile the equilateral hexagonal lattice (the cell must be square — the pitch is the cell's x extent). The kernels read each member as SDF_WPG_* from the generated sdf-isa.hlsli.
 */
export type SdfWallpaperGroup = "P1" | "P2" | "Pm" | "Pg" | "Cm" | "Pmm" | "Pmg" | "Pgg" | "Cmm" | "P4" | "P4M" | "P4G" | "P3" | "P3M1" | "P31M" | "P6" | "P6M";

export type SearchMethod = "Negamax" | "MonteCarlo";

export type SeatActivationPolicy = "Eager" | "OnDemand";

/**
 * A shade program a document uses (a palette row's, a look case's or the world's default): the program's identity, and the program once the document's table has supplied it. The identity is computed from the program's canonical bytes (KeyOf), never authored, so every use of one program names one row of the world's shades table and a program used by many creations is held, written and compiled once.
 */
export type ShadeReference = string | SdfShadeDefinition;

/**
 * A style mark on the wire (SdfShadeStyle): the world's default (render.styled) and a palette row's own (Styled) are this one shape. A style marks its material styled and carries no look: the banding and the ink are the material's shade program (the standard's celMaterial writes both), and the live world.styled off shades every styled material continuously and uninked. Presentation only; no field enters simulation state or the bake.
 */
export type ShadeStyleDocument = {
  /**
   * Whether the style is on; absent is on. False on a palette row keeps that material unstyled whatever the world's default is; false on render.styled leaves the world's default off.
   */
  enabled?: boolean | null;
};

/**
 * The engine-wide shadow tier: whether the shadow cascades render, and at what resolution. Each step down halves every cascade's texels along each side, a quarter of its memory and fill, so its shadows soften and lose their finest contacts over the same reach.
 */
export type ShadowTier = "Off" | "Low" | "Medium" | "High";

export type ShadowTierNullable = "Off" | "Low" | "Medium" | "High";

export type Shape = {
  at: number;
  value: [number, number, number];
  ease?: "Linear" | "Smooth" | "Step";
};

/**
 * The authored form of one GaussianPush bump: a gaussian displacement of the shape's local point applied before the primitive evaluates — p -= Push · exp(-|(p - Center) / Radii|²) (see Bumps). The pipeline's faceOffset cheek/muzzle bumps (pushed along local +Z) are two of these. Render-only, like Twist/Bend: Puck.SignedDistance.Queries.SdfFieldEvaluator does not interpret GaussianPush, so a shape carrying one is unreachable for deterministic field contact.
 */
export type ShapeBumpDocument = {
  /**
   * The bump's local center, in creation units.
   */
  center: DocumentVector3;
  /**
   * The per-axis Gaussian falloff radii, in creation units — clamped away from zero at normalization (GaussianPushMinRadius) so the exponent's divisor is never zero. Refused by name if any authored component is negative or non-finite (a magnitude is what the field reads; a negative radius states nothing a positive one does not).
   */
  radii: DocumentVector3;
  /**
   * The peak displacement at the center, in creation units (zero = an exact identity, still admitted — it still charges the per-copy instance count).
   */
  push: DocumentVector3;
};

/**
 * Shape-local cellular relief. Frequency and amplitude use creation units. Contact geometry retains the base shape; the fixed-point VM can evaluate the emitted field independently.
 */
export type ShapeCellsDocument = {
  frequency: number;
  amplitude: number;
  seed: number;
  mode: SdfCellMode;
  randomness: number;
};

/**
 * The authored form of a Sweep — a quadratic Bezier curve swept with a tapering, optionally bulging radius, optionally as helical strands orbiting the curve (the pipeline's hair locks and braid). Admitted only on TypeSweep (refused elsewhere, by name), and required there (a Sweep with no curve is refused, by name). Not a closed solid: refused alongside Panel, Trims, Flare, Shear, Bumps, and Domain on the same shape, and contributes no contact/collider geometry — Scale must be uniform (refused otherwise, by name) and multiplies every one of the curve's own lengths, exactly as it does for every other primitive's canonical unit dimensions.
 */
export type ShapeCurveDocument = {
  /**
   * The curve's first control point, in the shape's local (workbench) frame — creation units, or a state.<row>[.<key>] reference.
   */
  a: DocumentVector3;
  /**
   * The curve's middle control point.
   */
  b: DocumentVector3;
  /**
   * The curve's last control point.
   */
  c: DocumentVector3;
  /**
   * The sweep radius at t = 0; finite and strictly positive.
   */
  radiusStart: number;
  /**
   * The sweep radius at t = 1; finite and strictly positive.
   */
  radiusEnd: number;
  /**
   * The mid-span radius bulge amplitude (null = 0), added by bulge·sin(π·t)^0.65; refused past MaxSweepBulgeRatio times max(RadiusStart, RadiusEnd).
   */
  bulge?: number | null;
  /**
   * The helical strand count (null = 1), in [MinSweepStrands, MaxSweepStrands]. A count above 1 is render-only — refused for deterministic field contact by name, matching Sweep's own status.
   */
  strands?: number | null;
  /**
   * The strand orbit rate, in turns along the curve (null = 0); finite.
   */
  twist?: number | null;
  /**
   * The strand orbit radius, in creation units (null = 0); non-negative, finite, refused past MaxSweepStrandOffsetRatio times max(RadiusStart, RadiusEnd).
   */
  strandOffset?: number | null;
};

/**
 * A bounded sine or noise relief added to the shape's own field inside its own scope, the SDF-native height map (the relief is real geometry, so it shadows and self-occludes). Admitted on every closed primitive (Displace), evaluated at the shape's rigid frame like Cells. Render-only: contact rides the undisplaced primitive.
 */
export type ShapeDisplaceDocument = {
  /**
   * The per-axis frequency, in radians for sine or lattice cells for noise, per creation unit (each clamped to [-MaxFrequency, MaxFrequency]).
   */
  frequency: DocumentVector3;
  /**
   * The relief's height either way, creation units (clamped to [-MaxAmplitude, MaxAmplitude]).
   */
  amplitude: number;
  /**
   * Use fractal value noise in the shape's local axes. Lower frequencies stretch the relief along their axes. The default uses a product of sines.
   */
  noise?: boolean;
  /**
   * The farthest the relief carries the surface outward.
   */
  reach?: number;
};

/**
 * The persisted form of a placed shape. Position and Rotation are in the creation's frame, the engine's own (+Y up, −Z the creation's front, +X its right), and Scale is the primitive's size directly: see CreationGeometry's unit table.
 */
export type ShapeDocument = {
  /**
   * The shape's stable id.
   */
  id: number;
  /**
   * The optional player-given name, authored literally or through a containing world's Text state cell.
   */
  name?: DocumentIdentifier;
  /**
   * The primitive.
   */
  type: SdfSolidPrimitive;
  /**
   * The shape's position, in the creation's frame.
   */
  position: DocumentVector3;
  /**
   * The orientation.
   */
  rotation: DocumentQuaternion;
  /**
   * The per-axis scale — the primitive's size (see CreationGeometry).
   */
  scale: DocumentVector3;
  /**
   * The palette slot (null = 0).
   */
  material?: number | null;
  /**
   * The blend op name (null = Union).
   */
  blend?: SdfBlendOp | null;
  /**
   * The smooth-blend radius (null = 0): a number, or a state.<row>[.<key>] reference, so a blend's softness follows a cell and each write re-emits and rebakes the groups the shape sits in. Read it through SmoothRadius, which clamps a live value to MaxSmooth.
   */
  smooth?: DocumentScalar;
  /**
   * The composition group (null = ungrouped).
   */
  group?: number | null;
  /**
   * The shape's local twist rate (null = 0).
   */
  twist?: number | null;
  /**
   * The shape's shell thickness (null = 0, solid).
   */
  onion?: number | null;
  /**
   * The shape's local bend rate about Y (null = 0).
   */
  bend?: number | null;
  /**
   * The shape's inflation radius (null = 0).
   */
  dilate?: number | null;
  /**
   * The ordered SDF VM domain operators (ShapeDomainOp) applied to the shape's point in creation space, before its own translate/rotate/scale (null = none). Every op the copy expansion covers reaches contact as well as render; wallpaper does not expand, and a solid placement carrying one is refused at validation.
   */
  domain?: (ShapeDomainOp | null)[] | null;
  /**
   * The driver-fed rotations this shape rides (ShapeSwingDocument), any number (null = none), composed in the order written.
   */
  swings?: (ShapeSwingDocument | null)[] | null;
  /**
   * The driver-fed translations this shape rides (ShapeSlideDocument), any number (null = none). Applied after every swing, along the authored axis. Both facets are presentation-only — composed onto the shape's per-frame dynamic transform and read nowhere else, so the SDF program, the colliders, the solid field, and simulation state are all blind to them. A shape carrying Domain rides its own slot packed with its Parent chain's rigid delta (the identity with no parent), leaving nowhere for its OWN swing/slide to compose, so they are refused alongside a domain list at validation.
   */
  slides?: (ShapeSlideDocument | null)[] | null;
  /**
   * The Name of the shape this one hangs from (null = the creation root): the parent's animated motion carries this shape and its own pivots with it, so a forearm swung at the elbow also rides the upper arm's swing at the shoulder. The parent must be declared earlier in shapes (so a chain resolves in one pass and can never cycle); presentation-only on the same terms as the swings it composes with.
   */
  parent?: string | null;
  /**
   * The point this shape turns about (null = the pivot of its first swing, or its own position when it has neither): an effector's solve turns a bone about it (Joint). In the creation's frame, like every other point here. It changes no pose on its own.
   */
  joint?: DocumentVector3;
  /**
   * Only for Prism: top width divided by bottom width, finite in [0, 1]. Null uses 0.5; zero makes a triangular profile and one a rectangular profile. Scale holds bottom half-width, half-height and extrusion half-depth. Rotate the prism to reverse its taper.
   */
  taper?: number | null;
  /**
   * Optional Prism cross-section controls. Null uses a trapezoid; other profiles expose rounded rectangles, polygons, and ellipses with flat extruded caps.
   */
  profile?: SdfPrismProfileNullable | null;
  /**
   * Only for Prism: how the XY profile becomes a solid. Null or extrude sweeps it along local Z to scale.z. revolve sweeps it about the local Y axis with scale.z as the radial offset — zero gives a solid of revolution (a cowl, a boot cuff, a pauldron dome), a positive offset a ring. Renderable for every profile; a solid placement refuses it, because both contact compilers read a per-axis-scaled local box and a revolve reads scale.z as an offset rather than an extent.
   */
  lift?: SdfLiftNullable | null;
  /**
   * Only for Box, Prism, Cylinder and Cone: the edge-rounding radius in the creation's own units, finite and non-negative. The profile (and, for an extruded prism, its half-depth) insets by it and the field offsets back out, so the shape keeps its authored extent and its edges fillet; a Box without it is sharp, so boxes that touch meet as one solid, and a solid placement collides as the same rounded or sharp box. Refused by name past MaxRounding.
   */
  rounding?: number | null;
  /**
   * The shape's second-material inset face region (null = none) — see ShapePanelDocument. Render-only; refused by name on a Plane, on a shape carrying Domain ops or a non-zero Group, and on a creation that otherwise needs its own field scope.
   */
  panel?: ShapePanelDocument | null;
  /**
   * Only for Box, Cylinder and Prism (an extruded prism only — a revolve has no cap seam to bevel): the 45-degree edge-chamfer radius in the creation's own units, finite and non-negative. Refused by name past MaxChamfer, and refused by name alongside a nonzero Rounding on the same shape.
   */
  chamfer?: number | null;
  /**
   * The shape's second-material surface bands against other, earlier-declared shapes (null = none), at most MaxTrims — see ShapeTrimDocument. Render-only, like Panel; refused by name on a shape carrying Domain ops, a non-zero Group, or on a creation that otherwise needs its own field scope.
   */
  trims?: (ShapeTrimDocument | null)[] | null;
  /**
   * Whether this shape is a detail shape (null = false): excluded from contact (it never carves the contact field or the collider) while the baked frame samples it like any other shape, so a seam (a thin subtraction) or a rivet (a small union, its own material) bakes into the mesh and paints its footprint through the bake's point-sampled materials. Refused by name alongside Panel or Trims on the same shape.
   */
  detail?: boolean | null;
  /**
   * The shape's radial flare warp (null = none) — see ShapeFlareDocument. Admitted on every primitive; applies to the shape's own local point after Twist/Bend, in that order (twist, then bend, then flare), before the primitive's own scale. Render-only, like Twist/Bend.
   */
  flare?: ShapeFlareDocument | null;
  /**
   * Only for Superellipsoid: the generalizing exponent, finite in [MinSuperellipsoidExponent, MaxSuperellipsoidExponent] (null = MinSuperellipsoidExponent, the ellipsoid limit — an unauthored Superellipsoid is a plain ellipsoid).
   */
  exponent?: number | null;
  /**
   * The shape's Gaussian domain-push bumps (null = none), at most MaxBumps — see ShapeBumpDocument. Applied to the shape's own local point after Shear, before the primitive's own scale. Render-only, like Twist/Bend/Flare.
   */
  bumps?: (ShapeBumpDocument | null)[] | null;
  /**
   * A polynomial point shear with explicit target and driver axes.
   */
  shear?: ShapeShearDocument | null;
  /**
   * The shape's swept-curve geometry (null = none) — see ShapeCurveDocument. Admitted only, and required, on Sweep (refused elsewhere, by name; a Sweep with no curve is refused, by name); refused alongside Panel, Trims, Flare, Shear, Bumps, or Domain on the same shape.
   */
  curve?: ShapeCurveDocument | null;
  /**
   * The shape's per-instance lane-driven erosion (null = none) — see ShapeErodeDocument. Admitted on every primitive; its reach is this shape's own Reach, so it needs no separate authored magnitude.
   */
  erode?: ShapeErodeDocument | null;
  /**
   * Shape-local cellular relief, evaluated after geometry within its own field scope.
   */
  cells?: ShapeCellsDocument | null;
  /**
   * The shape's cross-coupled sinusoidal domain warp (null = none) — see ShapeWarpDocument. Applied to the shape's own local point after Bumps, before Elongate. Render-only.
   */
  warp?: ShapeWarpDocument | null;
  /**
   * The shape's geometric relief (null = none) — see ShapeDisplaceDocument. Added to the shape's own field inside its own scope. Render-only.
   */
  displace?: ShapeDisplaceDocument | null;
  /**
   * The half-extents the primitive's cross-section is swept over, creation units (null = none): Elongate, the capsule-from-sphere operator, applied last to the shape's own local point. Each component is clamped to [0, MaxElongate]. Render-only.
   */
  elongate?: DocumentVector3;
  /**
   * Only with a stairs Blend (StairsUnion, StairsIntersection, StairsSubtraction): the steps the seam takes over the blend radius Smooth, in [1, MaxSteps] (null = DefaultSteps).
   */
  steps?: number | null;
  /**
   * Only with a MorphBlend, and required by it: the lane and range the morph runs over — see ShapeMorphDocument.
   */
  morph?: ShapeMorphDocument | null;
  /**
   * How the shape's surface lights its surroundings with what its material shows (null = it lights nothing): Face lights from a box's face (its local +Z). The light is the mean of the material's painted albedo times its emissive over the face, so a console's interface or a marquee's lettering lights the room in its own colours, and the shape keeps its material and paints.
   */
  lightsAs?: ShapeLightForm | null;
  /**
   * The shape as a separable piece (null = not one) — see ShapePieceDocument: it owns a transform slot of its own that follows its parent's motion exactly (Piece), so it and the shapes hanging from it mesh once and come off as one rigid part. A form played in pieces flies only a creation's pieces when it declares any, layer by layer, and draws everything else whole: armour comes off a body without the body coming apart.
   */
  piece?: ShapePieceDocument | null;
};

/**
 * One domain operator authored on a ShapeDocument, applied in creation space — after the creation/placement frame chain (origin/rotation/scale) and before the shape's own translate/rotate/scale, so every entry in Domain shares one space regardless of kind. The wire form of SdfDomainOp: a $type-discriminated ordered list whose optional members ToDomainOps resolves.
 */
export type ShapeDomainOp = ShapeDomainOpSymmetry | ShapeDomainOpRepeat | ShapeDomainOpPolar | ShapeDomainOpWallpaper | ShapeDomainOpJitter | ShapeDomainOpLogSphere | null;

/**
 * Stochastic lattice fold — Jitter: a repeat whose every cell displaces, tumbles and recolours its copy by a hash of the cell. When Limit is bounded within the expansion copy budget it expands to exact rigid copies; larger limits and unbounded lattices collide through field-backed SdfJitterContactField.
 */
export type ShapeDomainOpJitter = {
  $type?: "jitter";
  /**
   * The per-axis cell spacing, creation units (clamped to at least 0.001 per axis).
   */
  spacing: DocumentVector3;
  /**
   * The peak-to-peak hashed displacement per axis, creation units; it must stay under the least spacing, and the shape's reach plus half of it under half the least spacing, or the copies cross their cell walls and the program refuses them.
   */
  amount: number;
  /**
   * The hash seed (null = 0).
   */
  seed?: number | null;
  /**
   * The hashed rotation's share of a half turn, in [0, 1] (null = 0, every copy upright).
   */
  tumble?: number | null;
  /**
   * The hashed palette rows a copy's material strides over (null = 0, geometric only); the palette must hold the rows the stride reaches.
   */
  materialVariants?: number | null;
  /**
   * How the displacement is distributed over the cell (null = White).
   */
  flavor?: SdfNoiseFlavor | null;
  /**
   * The point the lattice folds around, creation units (null = the creation origin).
   */
  origin?: DocumentVector3;
  /**
   * Optional per-axis repeat-cell limit in whole numbers [0, 1024]; absent leaves the lattice unbounded.
   */
  limit?: DocumentVector3;
  /**
   * Whether the jitter lattice has no finite cell limit.
   */
  isUnbounded?: boolean;
};

/**
 * Log-spherical shell fold — LogSphere: space tiled into self-similar shells about the origin, each a scaled copy of the prototype shell, so one shape repeats outward and inward at every scale. Render only: a scaled copy per shell has no rigid-copy expansion, so a solid placement carrying one is refused by name at validation.
 */
export type ShapeDomainOpLogSphere = {
  $type?: "logSphere";
  /**
   * The ratio between neighbouring shells' radii, above 1 (clamped to at least MinShellRatio).
   */
  shellRatio: number;
  /**
   * The spin each shell turns about the fold's Z axis, in radians per shell (null = 0, concentric shells).
   */
  twist?: number | null;
  /**
   * The point the shells centre on, creation units (null = the creation origin).
   */
  origin?: DocumentVector3;
};

/**
 * Angular domain repeat — Polar. Its sectors expand to one rigid copy each, so contact carries the full ring.
 */
export type ShapeDomainOpPolar = {
  $type?: "polar";
  /**
   * The sector count around the axis (clamped >= 1).
   */
  count: number;
  /**
   * The rotation axis (null = Y, the XZ ground plane).
   */
  axis?: SdfAxis | null;
  /**
   * Whether adjacent sectors mirror across their shared bisector (null = false).
   */
  mirror?: boolean | null;
  /**
   * The per-sector palette stride (null = 0, geometric only).
   */
  materialStride?: number | null;
  /**
   * The point the sector fold pivots around, creation units (null = the creation origin, the pivot this op has always used). A null origin is byte-identical to today's fold.
   */
  origin?: DocumentVector3;
};

/**
 * Linear domain repeat with inclusive cell indices. Finite ranges expand to rigid contact copies within the copy budget.
 */
export type ShapeDomainOpRepeat = {
  $type?: "repeat";
  /**
   * The per-axis cell spacing, creation units (clamped to >= 0.001 per axis, matching the builder's own floor).
   */
  spacing: DocumentVector3;
  /**
   * The first cell index per axis. If omitted, the lattice is open on the lower side.
   */
  start?: DocumentVector3;
  /**
   * The last cell index per axis. If omitted, the lattice is open on the upper side.
   */
  stop?: DocumentVector3;
  /**
   * The point the lattice's cell walls are laid about, creation units (null = the creation origin): a wall at half a spacing either side of it and every spacing on. The fold centres on the cell of that lattice the shape's own position lies in (CentreOf), so the copies sit at whole spacings from the shape wherever the origin lies, in render as in contact.
   */
  origin?: DocumentVector3;
  /**
   * Whether the lattice is open on any side.
   */
  isUnbounded?: boolean;
};

/**
 * Reflection fold across a plane — Symmetry. One authored half repeats mirror-imaged across the plane.
 */
export type ShapeDomainOpSymmetry = {
  $type?: "symmetry";
  /**
   * The plane normal, in the shape's creation-space frame (normalized at canonicalization; a zero/non-finite normal falls back to UnitX — the retired Mirror: true flag's exact fold).
   */
  normal: DocumentVector3;
  /**
   * The plane's signed offset along Normal (null = 0, through the creation origin).
   */
  offset?: number | null;
};

/**
 * Wallpaper-group lattice fold — Wallpaper. Render only: it has no rigid-copy expansion, so a solid placement carrying one is refused by name at validation.
 */
export type ShapeDomainOpWallpaper = {
  $type?: "wallpaper";
  /**
   * The wallpaper group: one whose fold is continuous (PMM, P4M, P3M1, P6M; see IsContinuous). A program refuses any other group by name when it builds.
   */
  group: SdfWallpaperGroup;
  /**
   * The lattice cell extents in the fold plane, creation units.
   */
  cell: DocumentVector2;
  /**
   * The repeat-cell limit per plane axis (null = UnboundedLimit per axis): a non-negative whole number of cells for a square group, and unbounded for a hex group, which is bounded by intersecting it with a bounding shape instead (LimitRefusal).
   */
  limit?: DocumentVector2;
  /**
   * The fold plane (null = XZ).
   */
  plane?: SdfPlane | null;
  /**
   * The parity-material stride (null = 0, geometric only).
   */
  materialStride?: number | null;
};

/**
 * The authored form of LaneErode — per-shape lane-driven erosion, the diegetic "the body IS the health bar" carrier: reads the riding dynamic slot's Lane component and, as it rises from From to To, dilates the shape inward — ragged-fronted by noise — until it is skipped entirely. Admitted on every primitive (Erode); applies to the shape's own local point, immediately before its own primitive emission (whatever Twist/ Bend/Flare/Shear/ Bumps the shape's own chain still applies land on the point as usual). A shape under no dynamic slot (a static placement, or a dynamic one with no bound lanes expression) reads lane 0. Render-only: LaneErode's remarks list the field-contact exclusion.
 */
export type ShapeErodeDocument = {
  /**
   * Which dynamic-slot lane drives the erosion.
   */
  lane: number | string;
  /**
   * The lane value where erosion begins (t = 0).
   */
  from: number;
  /**
   * The lane value where the shape is fully eroded (t = 1); may be less than From to run the fold in reverse (the shape grows IN as the lane rises — the torn-fabric use). Must differ from From.
   */
  to: number;
  /**
   * The erosion front's noise lattice frequency, cells per world unit (null = 1).
   */
  noise?: number | null;
};

/**
 * An axial cross-section profile with a linear endpoint change and sinusoidal bulge. The profile's axis, start scale, origin and span are authored explicitly. Render-only.
 */
export type ShapeFlareDocument = {
  /**
   * The linear flare rate at the far end of the span (dimensionless; s(1) = StartScale + Amount). Clamped to [MinAmount, MaxAmount].
   */
  amount: number;
  /**
   * The mid-span sinusoidal bulge amplitude (dimensionless, peaks at the span's midpoint). Clamped to [-MaxBulge, MaxBulge].
   */
  bulge: number;
  /**
   * The axial distance the profile runs over, in creation units; finite and strictly greater than zero, or the shape is refused at validation.
   */
  span: number;
  /**
   * The axial coordinate where the profile begins, in creation units (null = 0).
   */
  top?: number | null;
  /**
   * Profile axis in [0, 2].
   */
  axis?: number;
  /**
   * Positive radial scale at the span origin.
   */
  startScale?: number;
};

export type ShapeLightForm = "Face";

/**
 * The authored form of PushFieldMorph's parameters, carried by a shape whose Blend is Morph: the shape's own scope composes into the field before it by linear interpolation, the riding dynamic slot's Lane running the blend from the field (lane at From) to the shape (lane at To). A shape under no dynamic slot (a static placement) reads lane 0.
 */
export type ShapeMorphDocument = {
  /**
   * Which dynamic-slot lane drives the morph, in [0, 3].
   */
  lane: number | string;
  /**
   * The lane value where the field before the shape shows alone (t = 0).
   */
  from: number;
  /**
   * The lane value where the shape shows alone (t = 1); must differ from From.
   */
  to: number;
};

export type ShapeNonNullable = {
  clock: string;
  keys: Shape[];
};

export type ShapeNonNullable10 = {
  op: ShapeNonNullable9;
};

export type ShapeNonNullable11 = {
  op: "Argument";
  index: number;
};

export type ShapeNonNullable12 = {
  op: "Let";
  index: number;
  initializer: number;
  body: number;
};

export type ShapeNonNullable13 = {
  op: "LetRead";
  index: number;
};

export type ShapeNonNullable14 = "BoardShift" | "BoardRay" | "BoardImage" | "BoardSlide";

export type ShapeNonNullable15 = {
  op: ShapeNonNullable14;
  topology: string;
  index: string;
};

export type ShapeNonNullable16 = {
  index: number;
  initializer: number;
};

export type ShapeNonNullable17 = {
  op: "Call";
  subprogram: number;
  bindings?: ShapeNonNullable16[];
};

export type ShapeNonNullable18 = {
  op: "Constant";
  value: number;
};

export type ShapeNonNullable19 = "All" | "Any" | "Count" | "Sum" | "ArgMinimum" | "ArgMaximum";

export type ShapeNonNullable2 = {
  at: number;
  value: string;
  ease?: "Linear" | "Smooth" | "Step";
};

export type ShapeNonNullable20 = {
  op: ShapeNonNullable19;
  family: string;
  binder: string;
  subprogram: number;
  perTick?: number;
};

export type ShapeNonNullable21 = {
  zone: unknown;
};

export type ShapeNonNullable22 = {
  expression: unknown;
};

export type ShapeNonNullable23 = string | number | ShapeNonNullable21 | ShapeNonNullable22;

export type ShapeNonNullable24 = {
  channel: string;
  arguments?: ShapeNonNullable23[];
};

export type ShapeNonNullable25 = {
  binding: string;
  field: string;
};

export type ShapeNonNullable26 = {
  pool: string;
  slot: number;
  field: string;
};

export type ShapeNonNullable27 = {
  op: "Operand";
  name: StateChannelRef;
  key?: StateChannelRef;
};

export type ShapeNonNullable28 = {
  $type: "cell";
  name: StateChannelRef;
  key?: StateChannelRef;
};

export type ShapeNonNullable29 = {
  $type: "literal";
  value: string;
};

export type ShapeNonNullable3 = {
  clock: string;
  keys: ShapeNonNullable2[];
};

export type ShapeNonNullable30 = {
  $type: "embed";
  text: string;
  space?: string;
};

export type ShapeNonNullable31 = ShapeNonNullable28 | ShapeNonNullable29 | ShapeNonNullable30 | null;

export type ShapeNonNullable32 = {
  op: "Dot" | "Similarity" | "Identical";
  left: ShapeNonNullable31;
  right: ShapeNonNullable31;
};

export type ShapeNonNullable33 = ShapeNonNullable10 | ShapeNonNullable11 | ShapeNonNullable12 | ShapeNonNullable13 | ShapeNonNullable15 | ShapeNonNullable17 | ShapeNonNullable18 | ShapeNonNullable20 | ShapeNonNullable27 | ShapeNonNullable32 | null;

export type ShapeNonNullable34 = {
  name?: string;
  arity?: number;
  instructions: ShapeNonNullable33[];
};

export type ShapeNonNullable35 = {
  zone: ExpressionProgram;
};

export type ShapeNonNullable36 = {
  expression: ExpressionProgram;
};

export type ShapeNonNullable37 = string | number | ShapeNonNullable35 | ShapeNonNullable36;

export type ShapeNonNullable38 = {
  channel: string;
  arguments?: ShapeNonNullable37[];
};

export type ShapeNonNullable39 = {
  op: "Operand";
  name: unknown;
  key?: unknown;
};

export type ShapeNonNullable4 = {
  at: number;
  value: number | {
    [k: string]: unknown;
  };
  ease?: "Linear" | "Smooth" | "Step";
};

export type ShapeNonNullable40 = {
  $type: "cell";
  name: unknown;
  key?: unknown;
};

export type ShapeNonNullable41 = ShapeNonNullable40 | ShapeNonNullable29 | ShapeNonNullable30 | null;

export type ShapeNonNullable42 = {
  op: "Dot" | "Similarity" | "Identical";
  left: ShapeNonNullable41;
  right: ShapeNonNullable41;
};

export type ShapeNonNullable43 = ShapeNonNullable10 | ShapeNonNullable11 | ShapeNonNullable12 | ShapeNonNullable13 | ShapeNonNullable15 | ShapeNonNullable17 | ShapeNonNullable18 | ShapeNonNullable20 | ShapeNonNullable39 | ShapeNonNullable42 | null;

export type ShapeNonNullable44 = {
  name?: string;
  arity?: number;
  instructions: ShapeNonNullable43[];
};

export type ShapeNonNullable45 = {
  zone: ExpressionProgramNonNullable;
};

export type ShapeNonNullable46 = {
  expression: ExpressionProgramNonNullable;
};

export type ShapeNonNullable47 = string | number | ShapeNonNullable45 | ShapeNonNullable46;

export type ShapeNonNullable48 = {
  channel: string;
  arguments?: ShapeNonNullable47[];
};

export type ShapeNonNullable49 = {
  op: "Operand";
  name: StateChannelRefNonNullable2;
  key?: StateChannelRefNonNullable2;
};

export type ShapeNonNullable5 = {
  clock: string;
  keys: ShapeNonNullable4[];
};

export type ShapeNonNullable50 = {
  $type: "cell";
  name: StateChannelRefNonNullable2;
  key?: StateChannelRefNonNullable2;
};

export type ShapeNonNullable51 = ShapeNonNullable50 | ShapeNonNullable29 | ShapeNonNullable30 | null;

export type ShapeNonNullable52 = {
  op: "Dot" | "Similarity" | "Identical";
  left: ShapeNonNullable51;
  right: ShapeNonNullable51;
};

export type ShapeNonNullable53 = ShapeNonNullable10 | ShapeNonNullable11 | ShapeNonNullable12 | ShapeNonNullable13 | ShapeNonNullable15 | ShapeNonNullable17 | ShapeNonNullable18 | ShapeNonNullable20 | ShapeNonNullable49 | ShapeNonNullable52 | null;

export type ShapeNonNullable54 = {
  name?: string;
  arity?: number;
  instructions: ShapeNonNullable53[];
};

export type ShapeNonNullable55 = number | string | boolean;

export type ShapeNonNullable56 = {
  epochTick?: number;
  epochEngineTick?: number;
  y0?: string;
  v0?: string;
  substepTicks?: number;
};

export type ShapeNonNullable6 = {
  at: number;
  value: [number, number];
  ease?: "Linear" | "Smooth" | "Step";
};

export type ShapeNonNullable7 = {
  clock: string;
  keys: ShapeNonNullable6[];
};

export type ShapeNonNullable8 = {
  $type: "producer";
  name: string;
};

export type ShapeNonNullable9 = "ToFixed" | "ToInt" | "Add" | "Subtract" | "Multiply" | "Divide" | "Minimum" | "Maximum" | "Clamp" | "Remainder" | "BitAnd" | "BitOr" | "BitXor" | "BitNot" | "ShiftLeft" | "ShiftRight" | "ShiftRightLogical" | "Equal" | "NotEqual" | "Less" | "LessOrEqual" | "Greater" | "GreaterOrEqual" | "Select" | "SetBitCount" | "LeadingZeroCount" | "TrailingZeroCount" | "LowestSetBit" | "ClearLowestSetBit" | "RotateLeft" | "RotateRight" | "ByteSwap" | "ReverseBits" | "Negate" | "Absolute" | "ParallelBitExtract" | "ParallelBitDeposit" | "BitField" | "BitInsert" | "Sign" | "Pair" | "PairX" | "PairY" | "PairSwap" | "PairMaximum" | "PairMinimum" | "PairSum" | "PairDifference" | "PairTranslate" | "PairScale" | "MortonIndex" | "MortonX" | "MortonY" | "HilbertIndex" | "HilbertX" | "HilbertY" | "HexIndex" | "HexQ" | "HexR" | "HexRadius" | "HexEuclideanSquared" | "HexDistance" | "HexNeighbor" | "HexRotate" | "HexMirror" | "HexSwap" | "HexAdd" | "HexSubtract" | "HexMultiply" | "HexScale" | "HexTranslate" | "Layer" | "LayerOffset" | "LayerStart" | "LayerSize" | "SquareRoot" | "Sine" | "Cosine" | "ArcSine" | "ArcCosine" | "ArcTangent" | "ArcTangent2" | "Hypotenuse" | "SquareIndex" | "SquareX" | "SquareY" | "SquareRadius" | "SquareLength" | "SquareEuclideanSquared" | "SquareDistance" | "SquareChebyshev" | "SquareNeighbor" | "SquareRotate" | "SquareMirror" | "SquareSwap" | "SquareAdd" | "SquareSubtract" | "SquareMultiply" | "SquareScale" | "SquareTranslate" | "GreatestCommonDivisor" | "SimplestFraction" | "SimplestRatio" | "LeastCommonMultiple" | "FloorModulo" | "FloorDivide" | "FloorDivideModulo" | "DivideRemainder" | "Power" | "Logarithm" | "ModularPower" | "ModularInverse" | "ExtendedGreatestCommonDivisor" | "CycleForward" | "CycleDistance" | "SmallestMissing" | "IsPrime" | "PrimeAt" | "BinomialCoefficient" | "Factorial" | "SubsetRank" | "SubsetAt" | "SubsetMember" | "ArrangementRank" | "ArrangementAt" | "ArrangementMember" | "Floor" | "Ceiling" | "Round" | "ReplicationMask" | "RepeatBits" | "IsAbsent" | "Coalesce" | "Member" | "And" | "Or" | "Not" | "Hash" | "FingerprintAdd" | "FingerprintRemove" | "FingerprintUnion";

/**
 * A second-material inset face region carried by a ShapeDocument — one authored shape that reads as two: an eroded copy of the same primitive, offset along its own local face and composed with its own material, recessed into or raised proud of the plate. Authored as one shape that bakes two field operands; no budget admits or refuses them, StampShapeCount only reports that bake work (a panelled shape counts as 2).
 */
export type ShapePanelDocument = {
  /**
   * How far the panel copy shrinks on every local axis before it is placed — the copy's own scale is shape scale − Inset per axis (floored at MinimumScale), a sharp-cornered shrink rather than a rounded Minkowski erosion. The panel recipe changes the copy's primitive dimensions rather than applying Dilate to its field. Creation units. Finite and non-negative; refused by name past the shape's smallest local half-extent (the smallest of HalfExtent over the X, Y, and Z local axes) — past that the eroded copy is empty everywhere.
   */
  inset: number;
  /**
   * How far the panel's own face sits from the plate's face along Face, in creation units, exact whatever the Inset. Positive recesses it: the eroded copy is composed with Subtraction so its near face becomes the recess floor exactly Depth below the plate's face — the floor and walls shade with Material, the subtraction-shades-with-the-subtrahend convention the Moth's hood opening rides. Negative raises the panel proud by |Depth| instead: the copy is composed with Union, its far face standing |Depth| past the plate's own and its back end buried inside the plate. Finite; refused by name past ±2·h′, the eroded copy's own full extent along Face — deeper, a recess carves an enclosed void and a raise floats detached, both silent no-ops on the surface. See Resolve for the offset each case translates the copy by.
   */
  depth: number;
  /**
   * The panel's own palette slot — see Material. Clamped into [0, CreationDocument.PaletteSize) at normalization.
   */
  material: number;
  /**
   * The local direction the panel erodes and offsets against, read in the primitive's own local frame — before its placement transform, the same frame Domain ops read. Null defaults to +Z (the Prism extrude axis / a Box's front); a non-finite or zero-length authored value is refused by name, and a finite non-unit one is normalized at canonicalization, mirroring a domain op's own normal. Any primitive may author a curved face (a Cylinder's +X rim, say) — the erode/translate/blend recipe reads only Support along the axis, never the primitive's curvature.
   */
  face?: DocumentVector3;
};

/**
 * A separable piece (Piece): a rigid part that owns a transform slot of its own, following its parent's motion exactly while it is attached, so it and the shapes hanging from it mesh once and come off as one part. Pieces nest along the Parent chain: a piece rides the nearest piece above it, or the body when none is, and a shape that is not a piece rides the nearest piece above it as part of that piece. A form played in pieces sheds the creation's pieces layer by layer and assembles them in the reverse order. A piece rides whatever it is attached to until its own layer comes due, so a plate on a pauldron flies off still riding the pauldron when its layer is later, and leaves the pauldron on the body when its layer is earlier. A piece with a Lane also comes off on its own, outside any form change, while that lane reads at or above At, and goes back on when it falls below: the author maps any state (damage, a pose, a toggle) onto the lane in the look's lane expressions. Presentation only: nothing reaches state.
 */
export type ShapePieceDocument = {
  /**
   * The piece's layer, in [0, MaxLayer] (null = 0): a shed launches layer 0 first and each later layer the effect's pieceLayerSeconds after the one before; an assembly lands the highest layer first.
   */
  layer?: number | null;
  /**
   * The body render lane (IsSlotLane; a world lane is the same for every body, so it cannot take one body's plate off) that detaches the piece while it reads at or above At (null = the piece comes off only with its form). Admitted only with At.
   */
  lane?: number | string | null;
  /**
   * The lane value at and above which the piece is off; finite. Admitted only with Lane.
   */
  at?: number | null;
};

/**
 * Polynomial point shear: target += linear*driver + quadratic*driver² + cubic*driver³. Target and Driver are distinct axes in [0, 2]. Coefficients carry inverse powers of creation length.
 */
export type ShapeShearDocument = {
  linear: number;
  quadratic?: number;
  cubic?: number;
  target?: number;
  driver?: number;
};

/**
 * One driver-fed translation authored on a ShapeDocument: the shape slides along Axis by amplitude · wave(φ + phase) · w — a piston, a hull's bob, a breathing chest. Presentation-only on the same terms as ShapeSwingDocument.
 */
export type ShapeSlideDocument = {
  /**
   * The Name supplying (φ, w). An unresolvable name is refused at canonicalization.
   */
  driver: string;
  /**
   * The slide direction, in the creation's frame; normalized at canonicalization.
   */
  axis: DocumentVector3;
  /**
   * The peak offset in creation units, magnitude at most MaxAmplitude.
   */
  amplitude: DocumentScalar;
  /**
   * The phase offset added to the driver's phase, radians (null = 0).
   */
  phase?: DocumentScalar;
  /**
   * The waveform name (null = Sine); see CreationWave.
   */
  wave?: string | null;
};

/**
 * One driver-fed rotation authored on a ShapeDocument: the shape turns about Axis at Pivot by amplitude · wave(φ + phase) · w. Presentation-only — nothing downstream of the dynamic transform buffer reads it, so the SDF program, the analytic colliders, the compiled solid field, and every simulation value are untouched by an authored swing.
 */
export type ShapeSwingDocument = {
  /**
   * The Name supplying (φ, w). An unresolvable name is refused at canonicalization.
   */
  driver: string;
  /**
   * The joint the shape turns about, in the creation's frame — a shoulder or a hip, not the shape's own centre.
   */
  pivot: DocumentVector3;
  /**
   * The rotation axis, in the creation's frame; normalized at canonicalization. A positive angle turns right-handed about it.
   */
  axis: DocumentVector3;
  /**
   * The peak angle in radians, magnitude at most MaxAmplitude. A negative amplitude mirrors the swing, which is how a limb on the body's other side reads.
   */
  amplitude: DocumentScalar;
  /**
   * The phase offset added to the driver's phase, radians (null = 0) — how two limbs on one driver are put out of step (contralateral arms differ by π).
   */
  phase?: DocumentScalar;
  /**
   * The waveform name (null = Sine); see CreationWave.
   */
  wave?: string | null;
};

/**
 * A second-material band painted onto a ShapeDocument's own surface wherever it sits near another, earlier-declared shape in the same creation — the pipeline's ivory boot band (max(shin - .003, -ankleCut - .095)) generalized: the host's surface where it is within Width of the reference shape's own surface, painted with Material. Where ShapePanelDocument recesses or raises a copy of a shape's OWN geometry, a trim colors the host's surface against a REFERENCE shape's geometry instead — a Subtraction cutter riding the host's own Group is the common case (the carve's own edge becomes the trim's guide), or a plain plane-like Box authored purely to mark a seam. Authored as one shape that bakes two field operands (the host's own eroded copy plus the reference's own dilated copy); no budget admits or refuses them, StampShapeCount only reports that bake work.
 */
export type ShapeTrimDocument = {
  /**
   * The Name of another shape in the same creation, declared EARLIER in shapes (so a chain resolves in one pass and can never cycle — mirrors Parent's own rule). A Subtraction cutter riding the host's own Group is the common case; a plain plane-like Box with blend Union works too. Only the reference's own primitive geometry (type, scale, taper, profile, lift, rounding, chamfer) and pose are re-read; its own blend, domain, panel, and trims play no part in the band.
   */
  shape: string;
  /**
   * How far outward from the reference shape's own surface the band reaches, in creation units. Finite and positive; refused by name otherwise. Baked into the reference copy's own scale (a sharp-cornered growth — the mirror image of, and the same imprecision, Inset's own erosion already accepts) rather than a field-op dilation: it is the only way the reference's own offset survives composing through the macro's Intersection blend inside the one field scope both copies share — a field op applied after that blend would dilate the ALREADY-INTERSECTED result (eroding the host's own copy a second time by Width too), not the reference alone.
   */
  width: number;
  /**
   * The trim's own palette slot — see Material. Clamped into [0, CreationDocument.PaletteSize) at normalization. Used for both copies the macro composes, so whichever term the blend resolves to at a given point still paints the same color.
   */
  material: number;
  /**
   * The margin the trim's own scope must beat the host's already-present, unmodified surface by to render at all — a real Dilate field op at a POSITIVE radius on the host's own copy (exact and isolated: the copy is alone in the trim's scope at that point, so nothing else is affected). The scope pops via Union into the accumulator the host's own plain shape already folded into, and max(a, b) >= a makes a genuine erosion (a negative radius) provably always lose to that plain surface — the trim would never render — so the copy is instead nudged narrowly CLOSER than the plain surface by Inset, imperceptibly proud rather than inward: it loses everywhere by default (small) and wins only where the reference's own dilated copy does not additionally push the Intersection candidate past it, i.e. near the reference. Creation units, finite, in [0, MaxInset]; refused by name otherwise. Default 0.003 — just enough to clear the plain surface without z-fighting, the pipeline's own shin margin.
   */
  inset?: number;
};

/**
 * The authored form of DomainWarp: a bounded, cross-coupled sinusoidal warp of the shape's own local point (each axis moved by the sine of the next axis's coordinate) before its primitive evaluates, an organic wobble. Admitted on every primitive (Warp); applied after Bumps, before Elongate and the primitive's own scale. Render-only, like Flare: contact rides the unwarped primitive.
 */
export type ShapeWarpDocument = {
  /**
   * The per-axis angular frequency, radians per creation unit (each clamped to [-MaxFrequency, MaxFrequency]).
   */
  frequency: DocumentVector3;
  /**
   * The farthest the point moves per axis, creation units (clamped to [-MaxAmplitude, MaxAmplitude]).
   */
  amplitude: number;
  /**
   * The farthest the warp carries any point: the amplitude on every axis at once.
   */
  reach?: number;
};

/**
 * One numeric key of a Sort, in its declared precedence order.
 */
export type SortKey = {
  /**
   * The target itself for own-value sorting, or an attribute row over the zone's token domain.
   */
  row: StateChannelRefNonNullable;
  /**
   * Whether the greatest value comes first under this key.
   */
  descending?: boolean;
};

export type SourceDestination = "Presentation" | "Simulation" | "Passthrough";

export type SourceFit = "Cover" | "Contain" | "Stretch";

/**
 * A StateRow's continuous accumulation trait: the row's stored cell is a base value, and the read value advances with elapsed engine ticks at an exact per-second rational rate from the engine tick it was last explicitly set (EpochEngineTick). Used for regen, fractional accumulation, a day/night clock — anything that should move on its own between observations.
 */
export type StateAdvance = {
  /**
   * The rate's signed numerator, in the row's own displayed unit per second, or per unit of the parent for a nested advance (see this type's remarks). Negative accumulates downward (decay); zero is declared but inert, which holds a clock still.
   */
  perSecondNumerator: number;
  /**
   * The rate's denominator. Refused at zero or below.
   */
  perSecondDenominator: number;
  /**
   * The parent row a nested advance runs on: a document row whose slot advances. Absent, the advance runs on the engine's seconds.
   */
  by?: string | null;
  /**
   * The shape of a nested advance's rate over its parent's phase: pieces of a polynomial, each starting at a share of the parent's turn. Absent, the shape is one everywhere. Refused without By.
   */
  rate?: StateRatePiece[] | null;
};

export type StateAdvanceVariant2 = {
  /**
   * The rate's signed numerator, in the row's own displayed unit per second, or per unit of the parent for a nested advance (see this type's remarks). Negative accumulates downward (decay); zero is declared but inert, which holds a clock still.
   */
  perSecondNumerator: number;
  /**
   * The rate's denominator. Refused at zero or below.
   */
  perSecondDenominator: number;
  /**
   * The parent row a nested advance runs on: a document row whose slot advances. Absent, the advance runs on the engine's seconds.
   */
  by?: string | null;
  /**
   * The shape of a nested advance's rate over its parent's phase: pieces of a polynomial, each starting at a share of the parent's turn. Absent, the shape is one everywhere. Refused without By.
   */
  rate?: (StateRatePieceVariant2 | null)[] | null;
};

/**
 * A cell's own value-over-time timing state — the epoch(s), the second-order follower's sampled position and velocity, and a rotation's carried substep remainder — moved off the trait records (StateAdvance/StateDynamics/StateCycle, which keep only their authored parameters) onto the cell they time, so a key a write mints later starts its own clock from the tick it was created rather than sharing one baked into a trait every cell of the row would otherwise repeat.
 */
export type StateCellClock = {
  /**
   * The simulation tick this clock's rotation is measured from — the tick the cell's base value was last explicitly set, or its own behavior last changed. Read by StateCycle. A negative value is refused; in practice this can only be violated by an authored boot document, since every live settle rebases to the applying tick before validation sees it.
   */
  epochTick?: number;
  /**
   * The engine tick (TicksPerSecond per second) this clock's accumulation is measured from — the engine tick the cell's base value was last explicitly set, or its own behavior last changed. Read by StateAdvance alone; never derived from EpochTick at a simulation rate, since a live rate change must move neither. A negative value is refused, for the same reason EpochTick is.
   */
  epochEngineTick?: number;
  /**
   * A StateDynamics follower's position at EpochTick, as raw FixedQ4816 bits, independent of the carrying row's stored-value kind.
   */
  y0?: string;
  /**
   * A StateDynamics follower's velocity at EpochTick, per second, as raw FixedQ4816 bits.
   */
  v0?: string;
  /**
   * Elapsed ticks a StateCycle has already accumulated toward its next step at EpochTick; must be non-negative and less than the cycle's own ticksPerStep.
   */
  substepTicks?: number;
};

/**
 * A document's one reference to a state row, a cell key, a pool field, or a reserved channel. A live zone ($zones[…]) is a call whose one argument is a Zone.
 */
export type StateChannelRef = string | ShapeNonNullable24 | ShapeNonNullable25 | ShapeNonNullable26;

/**
 * A document's one reference to a state row, a cell key, a pool field, or a reserved channel. A live zone ($zones[…]) is a call whose one argument is a Zone.
 */
export type StateChannelRefNonNullable = string | ShapeNonNullable38 | ShapeNonNullable25 | ShapeNonNullable26;

/**
 * A document's one reference to a state row, a cell key, a pool field, or a reserved channel. A live zone ($zones[…]) is a call whose one argument is a Zone.
 */
export type StateChannelRefNonNullable2 = string | ShapeNonNullable48 | ShapeNonNullable25 | ShapeNonNullable26;

/**
 * A row's or cell's tick-indexed rotation trait: the value is a pure function of the server tick through a generator of the symmetry lattice's reflection group — Puck.Maths.SymmetryWord, the lattice's own thirty-step cycle when no Word is authored — raised to Power once per step. The generator's order is the loop's period, derived from the word rather than authored: a word of order twelve is a twelve-position dial, one of order twenty-four a day. Nothing accumulates and nothing is rebased: the mapping is tick-absolute for a fixed epoch/substep pair, so a replay, a reconnect, or a fresh read at any tick lands on the same bits.
 */
export type StateCycle = {
  /**
   * The generator as a word of reflections — mirror nodes, one to eight, applied first to last — or null for the lattice's own cycle. A word that moves no node is refused: it loops nothing.
   */
  word?: number[] | null;
  /**
   * How many applications of the generator one step is; nonzero, and smaller in magnitude than the generator's order, since a power reduces modulo the order and a multiple of it would be the identity.
   */
  power?: number;
  /**
   * What the cell reads; must suit the carrying row's CellKind.
   */
  output?: CycleOutput;
  /**
   * The server ticks one step lasts; refused at zero or below.
   */
  ticksPerStep?: number;
};

export type StateDomainCellsOf = {
  $type?: "cellsOf";
  /**
   * The state.lattices topology this row lies over.
   */
  topology: string;
  /**
   * The value a sparse (board) cell reads before it is ever written; meaningless for the dense physical-field case, whose unwritten value is the field trait's own initial instead.
   */
  empty?: number;
};

export type StateDomainKeys = {
  $type?: "keys";
};

export type StateDomainKeysOf = {
  $type?: "keysOf";
  /**
   * The row whose keys this row's own keys are drawn from.
   */
  row: CellName;
  /**
   * Whether cell order carries gameplay meaning (a pile) rather than being incidental.
   */
  ordered?: boolean;
};

export type StateDomainRing = {
  $type?: "ring";
  /**
   * How many pushes the ring keeps, from 1 to MaxCellsPerRow.
   */
  capacity: number;
  /**
   * The value read for an age older than the ring holds.
   */
  empty?: number;
};

export type StateDomainSlot = {
  $type?: "slot";
};

export type StateDomainTally = {
  $type?: "tally";
  /**
   * The most distinct keys the row holds between resets, from 1 to MaxCapacity.
   */
  capacity: number;
};

export type StateDomainWindow = {
  $type?: "window";
  /**
   * The most entries the window holds at once, from 1 to MaxCapacity.
   */
  capacity: number;
  /**
   * Which associative summary (WindowMonoid) the window maintains.
   */
  monoid: WindowMonoid;
  /**
   * Optional tick-span length: when positive, only entries pushed within the last Ticks simulation ticks contribute to the aggregate; zero for an entry-count window.
   */
  ticks?: number;
  /**
   * The value read for min/max/primary aggregate while the window holds no live entries (default zero; count, sum and mean always read zero when empty).
   */
  empty?: number;
};

/**
 * A StateCell/StateRow's second-order easing trait: the STORED value stays the TRUTH (what rules, gates, and comparands read), while an eased read (StateReader) computes a second-order follower's current sample from the carrying cell's own Y0/ V0 at its EpochTick, chasing the stored value as its target — the closed-form counterpart to StateAdvance's linear accumulation, no per-tick work either. An explicit write REBASES: the cell's clock Y0/V0 become the eased value and velocity computed AT the write's own tick, and EpochTick becomes that tick — the same rebase discipline StateAdvance's own write rule follows, so a retune never jumps. A cell composed with this trait but no clock yet (never settled or explicitly written) reads its own stored value as the follower's position, at rest — see TryEvaluateDynamics.
 */
export type StateDynamics = {
  /**
   * The referenced dynamics row name; must resolve.
   */
  row: string;
};

export type StateEnum = {
  /**
   * The enum's stable name, unique within the section.
   */
  name: CellName;
  /**
   * The member names in value order; member i is the value i.
   */
  members: CellName[];
};

export type StateFamily = {
  /**
   * The family's stable name; never a row name of its own. It is a state name the document declares, so a module imported under an alias qualifies it with the member rows it names by convention (moved$bank and moved$bank0 together), and every read of the family follows.
   */
  name: CellName;
  /**
   * How many member rows the family holds, 1..MaxRows. When Indices or Members is declared, this is that list's length.
   */
  size: number;
  /**
   * The family index each member carries, in member order, or null when the members are indexed 0..Size-1 with no gaps. A family index is what <family>[i] selects on, so an index the list omits is a gap that selects no row.
   */
  indices?: number[] | null;
  /**
   * The member rows' own names, in member order, or null when the members are named by the <name><index> convention.
   */
  members?: CellName[] | null;
};

/**
 * An authored stochastic source — the vocabulary for every randomness declaration in the document: a name generator, a dialogue line, a loot roll, a flat weighted draw, a multiset sample, a random census, and a drawn host backend all reduce to a source of this family, sampled at an authored moment into an authored site (see Draw).
 */
export type StateGenerator = {
  /**
   * Which draw shape this source fires.
   */
  source?: GeneratorSource;
  /**
   * Markov only: the context every emission begins from. Must name a declared context.
   */
  start?: CellName | null;
  /**
   * Markov only: the maximum tokens one emission may draw before refusing by name, 1..MaxEmissionBound. Left at DefaultBound by a numeric source.
   */
  bound?: number;
  /**
   * Markov only: the declared contexts, at least one, uniquely keyed.
   */
  contexts?: GeneratorContext[] | null;
  /**
   * Markov, weighted numeric and symmetry orbit: how the entries are consumed (see GeneratorMode).
   */
  mode?: GeneratorMode;
  /**
   * UniformRange only: the closed range's inclusive lower bound — both bounds present or neither. Raw-encoded per the destination site's CellKind (raw FixedQ4816 bits for a fixed site) — unlike a site row's own min/max, which a fixed row authors as decimal text, since a source is not bound to one site and cannot know the kind it will write.
   */
  rangeMin?: number | null;
  /**
   * UniformRange only: the inclusive upper bound, same encoding as RangeMin.
   */
  rangeMax?: number | null;
  /**
   * WeightedNumeric only: the weighted numeric outcomes, at least one, at least one carrying a non-zero weight; under an exhausting Mode each outcome contributes Multiplicity units to the pass.
   */
  weighted?: GeneratorWeightedNumeric[] | null;
  /**
   * SymmetryOrbit only: the ring, 0..7, whose thirty nodes are the units — exactly one of Ring and Node.
   */
  ring?: number | null;
  /**
   * SymmetryOrbit only: the node, 0..239, whose orbit under Word is the units.
   */
  node?: number | null;
  /**
   * SymmetryOrbit beside Node only: the word of reflections (one to eight mirror nodes, applied first to last) the orbit is taken under, or null for the lattice's own cycle — the same generator vocabulary a StateCycle authors.
   */
  word?: number[] | null;
  /**
   * The extended-generator facet (see GeneratorExtended), or null for the ordinary Pcg32XshRr generator every other source draws through.
   */
  extended?: GeneratorExtended | null;
};

export type StateGeneratorVariant2 = {
  /**
   * Which draw shape this source fires.
   */
  source?: GeneratorSource;
  /**
   * Markov only: the context every emission begins from. Must name a declared context.
   */
  start?: CellName | null;
  /**
   * Markov only: the maximum tokens one emission may draw before refusing by name, 1..MaxEmissionBound. Left at DefaultBound by a numeric source.
   */
  bound?: number;
  /**
   * Markov only: the declared contexts, at least one, uniquely keyed.
   */
  contexts?: (GeneratorContextVariant2 | null)[] | null;
  /**
   * Markov, weighted numeric and symmetry orbit: how the entries are consumed (see GeneratorMode).
   */
  mode?: GeneratorMode;
  /**
   * UniformRange only: the closed range's inclusive lower bound — both bounds present or neither. Raw-encoded per the destination site's CellKind (raw FixedQ4816 bits for a fixed site) — unlike a site row's own min/max, which a fixed row authors as decimal text, since a source is not bound to one site and cannot know the kind it will write.
   */
  rangeMin?: number | null;
  /**
   * UniformRange only: the inclusive upper bound, same encoding as RangeMin.
   */
  rangeMax?: number | null;
  /**
   * WeightedNumeric only: the weighted numeric outcomes, at least one, at least one carrying a non-zero weight; under an exhausting Mode each outcome contributes Multiplicity units to the pass.
   */
  weighted?: (GeneratorWeightedNumeric | null)[] | null;
  /**
   * SymmetryOrbit only: the ring, 0..7, whose thirty nodes are the units — exactly one of Ring and Node.
   */
  ring?: number | null;
  /**
   * SymmetryOrbit only: the node, 0..239, whose orbit under Word is the units.
   */
  node?: number | null;
  /**
   * SymmetryOrbit beside Node only: the word of reflections (one to eight mirror nodes, applied first to last) the orbit is taken under, or null for the lattice's own cycle — the same generator vocabulary a StateCycle authors.
   */
  word?: number[] | null;
  /**
   * The extended-generator facet (see GeneratorExtended), or null for the ordinary Pcg32XshRr generator every other source draws through.
   */
  extended?: GeneratorExtended | null;
};

export type StateInteger = number | string | ExpressionProgram;

export type StateOverflow = "Refuse" | "Saturate";

export type StatePairPool = {
  name: CellName;
  record: CellName;
  leftPool: CellName;
  rightPool: CellName;
  maxLive: number;
  directed?: boolean;
  allowSelf?: boolean;
  snapshot?: StatePoolSnapshot | null;
  /**
   * Gets the immutable statically live pair slots.
   */
  initial?: (StatePoolSeed | null)[] | null;
};

export type StatePool = {
  name: CellName;
  record: CellName;
  capacity: number;
  snapshot?: StatePoolSnapshot | null;
  /**
   * Gets the immutable statically live instances.
   */
  initial?: (StatePoolSeed | null)[] | null;
};

export type StatePoolField = {
  name: CellName;
  kind?: CellKindNonNullable;
  min?: number | null;
  max?: number | null;
  overflow?: StateOverflow;
  enum?: CellName | null;
  space?: CellName | null;
  dimensions?: number | null;
  advance?: StateAdvanceVariant2 | null;
  /**
   * Gets an immutable snapshot of the declared default.
   */
  default?: CellValue | null;
};

/**
 * One statically live pool slot and its field overrides.
 */
export type StatePoolSeed = {
  slot: number;
  leftSlot?: number | null;
  rightSlot?: number | null;
  /**
   * Gets the immutable field overrides.
   */
  values?: (StatePoolValue | null)[] | null;
};

export type StatePoolSeedList = (StatePoolSeed | null)[];

/**
 * The complete persistent allocator continuation of one pool: every slot generation, including dead slots, plus the currently live instances and their field values.
 */
export type StatePoolSnapshot = {
  /**
   * Gets one generation per pool slot.
   */
  generations: Int64List;
  /**
   * Gets the immutable live instances in ascending slot order.
   */
  live?: StatePoolSeedList | null;
};

/**
 * One field override in a statically seeded pool instance.
 */
export type StatePoolValue = {
  field: CellName;
  clock?: StateCellClock | null;
  /**
   * Gets an immutable snapshot of the field value.
   */
  value: CellValue | null;
};

/**
 * One piece of a nested advance's rate shape (Rate): a polynomial in the parent's phase that holds from From to the next piece's start, or to the end of the turn.
 */
export type StateRatePiece = {
  /**
   * Where the piece starts, as an exact share of the parent's turn: digits with an optional decimal fraction, or a quotient such as 5/8. The first piece starts at zero, and each later one after the one before and below one.
   */
  from: string;
  /**
   * The polynomial's exact coefficients in the parent's phase, constant term first, each spelled as From is.
   */
  coefficients: string[];
};

export type StateRatePieceVariant2 = {
  /**
   * Where the piece starts, as an exact share of the parent's turn: digits with an optional decimal fraction, or a quotient such as 5/8. The first piece starts at zero, and each later one after the one before and below one.
   */
  from: string;
  /**
   * The polynomial's exact coefficients in the parent's phase, constant term first, each spelled as From is.
   */
  coefficients: (string | null)[];
};

export type StateRecord = {
  name: CellName;
  /**
   * Gets the immutable field declarations in authored order.
   */
  fields?: (StatePoolField | null)[] | null;
};

export type StateSpace = {
  /**
   * The stable space name, unique within the section.
   */
  name: CellName;
  /**
   * Gets how the space's vectors are admitted, compared and combined; Cosine unless the document names another.
   */
  metric?: VectorMetric;
  /**
   * Gets the size of one component step of a Euclidean space, in the author's own units: a component holds a value in [-127, 127] steps, so a coordinate spans ±127 × scale. Required and positive for a Euclidean space; absent for a cosine one. Typed Decimal so a document number reads exactly; the engine computes with ScaleRaw.
   */
  scale?: number | null;
  /**
   * The model name, non-empty and at most 128 characters.
   */
  model: string | null;
  /**
   * The model revision, non-empty and at most 128 characters.
   */
  revision: string | null;
  /**
   * The component dimension count, in [8, 1024].
   */
  dimensions: number;
};

/**
 * The closed set of atomic state transforms. Each folds one candidate document and journals once.
 */
export type StateTransform = StateTransformTransfer | StateTransformSetRay | StateTransformPushRay | StateTransformShuffle | StateTransformSort | StateTransformSolveFinite | StateTransformWriteSet | StateTransformBoardCombine | StateTransformBoardDistance | StateTransformBoardHops | StateTransformArrange | StateTransformCopyRow | StateTransformComponents | StateTransformClearEnclosed | StateTransformObserve | StateTransformMix | StateTransformMean | StateTransformNearest | StateTransformRemember | StateTransformVectorPoint | null;

/**
 * Reorders an ordered zone of at most 20 tokens into the arrangement at a Lehmer rank read from an integer cell — the inverse of $reduce:arrangementRank: rank 0 is the token domain's own order, and a rank at or past k! refuses.
 */
export type StateTransformArrange = {
  $type?: "arrange";
  /**
   * The ordered zone.
   */
  row: StateChannelRefNonNullable;
  /**
   * The integer row the rank is read from.
   */
  from: StateChannelRefNonNullable;
  /**
   * The cell of that row, or null for its slot cell.
   */
  fromKey?: StateChannelRefNonNullable;
};

/**
 * Rewrites a board from one or two boards over the same topology in one journaled mutation: the set algebra $board:mask and the bit operators give a board of at most 64 cells, for a board of any size, computed on the boards' value planes a word at a time. A cell is a member when its value is not its board's empty; every member of the result is written as Value and every other cell as the board's empty, and a cell that already holds what it would be written is left as it stands.
 */
export type StateTransformBoardCombine = {
  $type?: "boardCombine";
  /**
   * The board written.
   */
  row: StateChannelRefNonNullable;
  /**
   * What is written.
   */
  operation: BoardCombineOp;
  /**
   * The first source board, over the same topology; absent for Fill and Clear.
   */
  left?: StateChannelRefNonNullable;
  /**
   * The second source board for the two-board operations, and the cells a Reach passes through.
   */
  right?: StateChannelRefNonNullable;
  /**
   * The direction a Shift steps along.
   */
  direction?: string | null;
  /**
   * The point-group element an Image carries through.
   */
  element?: string | null;
  /**
   * The value written to every member; never the board's own empty.
   */
  value?: number;
};

/**
 * Writes into an integer board every cell's cheapest path cost to the nearest goal, in one journaled mutation: the whole-board answer the pathCost board query gives for one origin and one target, for a flow field, an influence map or a nearest-goal field every unit reads a cell at a time. A path steps to a neighbour along any direction of the topology and costs the sum of the Cost values of the cells it steps onto; a cell of negative cost is never stepped onto. A goal reads 0 whatever its own cost, an impassable cell that is no goal reads the cheapest step off it, and a cell from which no goal is reachable within the limit reads Unreached. Only cells whose value changes are written.
 */
export type StateTransformBoardDistance = {
  $type?: "boardDistance";
  /**
   * The integer board written. Its declared upper bound limits the distances it holds as Limit does, and it admits 0 and Unreached.
   */
  row: StateChannelRefNonNullable;
  /**
   * The integer board of entry costs, over the same topology.
   */
  cost: StateChannelRefNonNullable;
  /**
   * The goals: the members of a board over the same topology (cells whose value differs from that board's empty value), or a declared cell set.
   */
  goals: StateChannelRefNonNullable;
  /**
   * The greatest distance written, zero or more; absent for none beyond the row's upper bound.
   */
  limit?: number | null;
  /**
   * The value a cell with no goal within the limit reads: negative, or greater than the greatest distance written, so no distance reads as it.
   */
  unreached?: number;
};

/**
 * Writes into an integer board every cell's fewest hops from one source cell, in one firing: the field the jumpDistance board query answers for one destination, for every destination at once, as a halma or Chinese checkers move, or a chain of jumps, reaches them. A hop follows one direction twice, over a cell of Board that is occupied (its value differs from that board's empty value) onto an empty cell beyond it; a chain may change direction, and the source counts as vacated throughout. The source reads 0, every cell a chain reaches its fewest hops, and every other cell Unreached. Only cells whose value changes are written.
 */
export type StateTransformBoardHops = {
  $type?: "boardHops";
  /**
   * The integer board written. It admits 0 and Unreached, and its declared upper bound limits the hops it holds: a cell farther reads unreached.
   */
  row: StateChannelRefNonNullable;
  /**
   * The board read for occupancy, over the same topology.
   */
  board: StateChannelRefNonNullable;
  /**
   * The source cell: a cell of the topology, or a dynamic key naming one.
   */
  from: StateChannelRefNonNullable;
  /**
   * The value a cell no chain reaches reads: negative, or greater than the most hops the row holds, so no hop count reads as it.
   */
  unreached?: number;
};

/**
 * Clears every group of cells valued Lower..Upper beside the cell From names that has no liberty in the boundary range, writing the board's empty value over its members. The write-path twin of $board:enclosedAt, applied after the value lands.
 */
export type StateTransformClearEnclosed = {
  $type?: "clearEnclosed";
  /**
   * The board.
   */
  row: StateChannelRefNonNullable;
  /**
   * The placed value's cell: a literal cell key, or any dynamic key spelling a write accepts.
   */
  from: StateChannelRefNonNullable;
  /**
   * The enclosed range's inclusive low end; the board's empty value lies outside it.
   */
  lower: StateInteger;
  /**
   * The enclosed range's inclusive high end.
   */
  upper: StateInteger;
  /**
   * The liberty range's inclusive low end. Defaults to the board's empty value.
   */
  boundaryLower?: StateInteger;
  /**
   * The liberty range's inclusive high end. Defaults to the board's empty value.
   */
  boundaryUpper?: StateInteger;
};

/**
 * Publishes the connected components of a graph its rows hold: under each member's key, the label of the component it belongs to, the least member id that component holds; and under each label, the component's sum of each of the members' amounts. The graph is the members and the links between them, a link joining its two ends while both are members (and, with Active, while its switch is on). The projection follows the rows it reads through their changes, so a firing's work is proportional to what moved since the last, and writes only cells whose value differs; what it publishes is a function of the rows alone.
 */
export type StateTransformComponents = {
  $type?: "components";
  /**
   * The keyed row whose live keys are the members. A member's key spells its id, a positive integer; a cell under any other key is not a member.
   */
  members: StateChannelRefNonNullable;
  /**
   * The keyed Int row of each link's first end, a member id, under the link's own key.
   */
  from: StateChannelRefNonNullable;
  /**
   * The keyed Int row of each link's second end.
   */
  to: StateChannelRefNonNullable;
  /**
   * The keyed Int row each member's label is written into, under the member's key.
   */
  labels: StateChannelRefNonNullable;
  /**
   * The amounts summed over each component.
   */
  sums?: (ComponentSum | null)[] | null;
  /**
   * An optional keyed Int row by link key: a link joins its ends only while its cell there is positive. Without it, every link whose ends are both members joins them.
   */
  active?: StateChannelRefNonNullable;
  /**
   * An optional keyed Int row the projection sets to 1 under every member whose label, held amounts or component totals it rewrote, and under every member that left; the rules that read it remove each key they handled. It needs room for the members: a mark that finds the row full is owed to a later firing. Every sum names a Held row when it is given.
   */
  changed?: StateChannelRefNonNullable;
  /**
   * An optional Text slot, with Changed: it records the revision of the rules that sweep Changed, and when those rules change (a reload that edits them) every member is marked changed once, so the new rules see them all.
   */
  revision?: StateChannelRefNonNullable;
};

/**
 * Writes every cell of a keyed numeric row into the cell of another under the same key, in one firing: a whole row's snapshot or restore (each piece's square kept before a move, a game set back to its start) without a binding per cell. Cells of Row whose key From does not hold keep their value.
 */
export type StateTransformCopyRow = {
  $type?: "copyRow";
  /**
   * The keyed row written.
   */
  row: StateChannelRefNonNullable;
  /**
   * The keyed row read, of the same kind.
   */
  from: StateChannelRefNonNullable;
};

/**
 * Writes the normalized sum of every candidate cell of a table.
 */
export type StateTransformMean = {
  $type?: "mean";
  /**
   * The source vector table.
   */
  from: string;
  /**
   * The target vector cell or slot.
   */
  into: string;
  /**
   * Optional boolean filter row.
   */
  where?: StateChannelRefNonNullable;
};

/**
 * Writes the normalized sum of 1 to MaxMixTerms weighted vector terms.
 */
export type StateTransformMix = {
  $type?: "mix";
  /**
   * The target vector cell or slot.
   */
  into: string;
  /**
   * The weighted vector terms.
   */
  terms: (VectorTerm | null)[];
};

/**
 * Writes the closest cells of a table.
 */
export type StateTransformNearest = {
  $type?: "nearest";
  /**
   * The source vector table.
   */
  from: string;
  /**
   * The query vector cell, slot, or literal.
   */
  query: string;
  /**
   * The destination table or slot.
   */
  into: StateChannelRefNonNullable;
  /**
   * How many nearest results to recall.
   */
  k: number;
  /**
   * Optional threshold score.
   */
  threshold?: string | null;
  /**
   * Optional boolean row filter.
   */
  where?: StateChannelRefNonNullable;
  /**
   * Optional key to exclude from candidates.
   */
  exclude?: StateChannelRefNonNullable;
  /**
   * Whether to rank lower scores first.
   */
  farthest?: boolean;
};

/**
 * Refreshes a knowledge board from its declared source and visibility mask; authority only.
 */
export type StateTransformObserve = {
  $type?: "observe";
  /**
   * A row name or literal key as plain text, or an object identifying a reserved channel, lexical pool field, or static pool field.
   */
  row: StateChannelRefNonNullable;
};

/**
 * Moves one live origin token and the outward tokens selected by PushPattern one topology cell. A token selected by StopPattern blocks the whole move, including when it is also selected by PushPattern. Other occupants remain in place. The mover is the first run symbol; pushed tokens follow in ascending pool-slot order within each cell, and the first cell without a pushed token contributes its passable occupants, or Empty when physically empty, as the terminator. The whole word must match Pattern, otherwise no token moves.
 */
export type StateTransformPushRay = {
  $type?: "pushRay";
  /**
   * The sole pool whose live instances participate.
   */
  pool: CellName;
  /**
   * The integer field holding each token's topology cell ordinal.
   */
  cell: CellName;
  /**
   * The scalar field supplying each token's pattern symbol.
   */
  value: CellName;
  /**
   * The selected pool's live Cell field, which identifies the one mover; other tokens sharing its origin remain in place.
   */
  from: StateChannelRefNonNullable;
  /**
   * The lattice the cell ordinals address.
   */
  topology: CellName;
  /**
   * A direction in that topology.
   */
  direction: CellName;
  /**
   * The pattern matched against the movable run followed by the passable or empty terminator.
   */
  pattern: StateChannelRefNonNullable;
  /**
   * The integer pattern selecting occupants that join the moving run.
   */
  pushPattern: StateChannelRefNonNullable;
  /**
   * The integer pattern selecting occupants that block the move.
   */
  stopPattern: StateChannelRefNonNullable;
  /**
   * The explicit symbol contributed by the first unoccupied cell.
   */
  empty: number;
};

/**
 * Stores a vector unless the table already holds a near-duplicate.
 */
export type StateTransformRemember = {
  $type?: "remember";
  /**
   * The destination vector table.
   */
  into: StateChannelRefNonNullable;
  /**
   * The key to write.
   */
  key: StateChannelRefNonNullable;
  /**
   * The source vector.
   */
  from: string;
  /**
   * Cosine similarity threshold in [0, 1].
   */
  unlessWithin: string;
};

/**
 * Writes the longest run a patterns row accepts, walked from the origin outward: the same prefix semantics as the $match operand's prefix facet, landed back on the board instead of read as a fact. Refuses when the accepted prefix is empty, so an author closes a run with the required symbol (a bracket capture is plus(through) . symbol(until)) rather than an unbounded one running off the board.
 */
export type StateTransformSetRay = {
  $type?: "setRay";
  /**
   * The board row.
   */
  row: StateChannelRefNonNullable;
  /**
   * The origin key, excluded from the read word and the write.
   */
  from: StateChannelRefNonNullable;
  /**
   * A direction in the board's topology.
   */
  direction: CellName;
  /**
   * A patterns row over the board's own raw values (kind Int).
   */
  pattern: StateChannelRefNonNullable;
  /**
   * The replacement value written to every cell of the accepted prefix.
   */
  value: number;
};

/**
 * Reorders a row's cells by value in place by one Fisher-Yates pass over the named redrawable integer streamDraw site: n cells make n - 1 unbiased bounded selections. The cursor counts every raw word, including rejections, so reopening it reproduces the permutation.
 */
export type StateTransformShuffle = {
  $type?: "shuffle";
  /**
   * Any ordered zone or keyed row.
   */
  row: StateChannelRefNonNullable;
  /**
   * The integer streamDraw site supplying the samples.
   */
  draw: StateChannelRefNonNullable;
};

/**
 * Finds and publishes a satisfying assignment to integer state slots as one firing.
 */
export type StateTransformSolveFinite = {
  $type?: "solveFinite";
  /**
   * Unknowns in deterministic tie-break order.
   */
  variables: (FiniteUnknown | null)[];
  /**
   * Binary compatibility tables, all required to hold.
   */
  relations: (FiniteRelation | null)[];
  /**
   * Maximum work units for the selected solver.
   */
  budget?: number;
  /**
   * Optional weighted distinct-target model. It cannot be combined with binary relations.
   */
  assignment?: AssignmentModel | null;
  /**
   * Optional shared-capacity model. It cannot be combined with an assignment or binary relations.
   */
  knapsack?: KnapsackModel | null;
  /**
   * Optional integer slot that records a verdict instead of refusing the firing: 0 when the solver answered, 1 when it proved no legal answer exists (or a checked choice is illegal), 2 when its budget ran out first. A refusal that is not a verdict about the problem, such as an absent input, still refuses.
   */
  refusal?: StateChannelRefNonNullable;
  /**
   * Optional count of every answer a compatibility solve admits, under its own budget; not with an assignment or a knapsack.
   */
  count?: FiniteCount | null;
};

/**
 * Stably reorders a row by numeric keys in precedence order. Naming the target row as the sole key orders its own values; otherwise the target is an ordered zone and the keys are token attributes.
 */
export type StateTransformSort = {
  $type?: "sort";
  /**
   * A keyed or ordered numeric row for own-value sorting, or an ordered zone for attributes.
   */
  row: StateChannelRefNonNullable;
  /**
   * One or more distinct numeric key rows, each carrying its own direction. Attribute rows must share the zone's token domain. A sole key naming the target reads its own stored values.
   */
  by: (SortKey | null)[];
};

/**
 * Moves selected tokens, preserving identity. A random draw advances only when the whole transfer commits.
 */
export type StateTransformTransfer = {
  $type?: "transfer";
  /**
   * The source zone — a zone name, or in an authored rule a live zone ($zones[<index>], an entry of the rule's Zones table selected before each firing; an index selecting none refuses the transfer by name).
   */
  from: StateChannelRefNonNullable;
  /**
   * The destination zone, on the same terms as From.
   */
  to: StateChannelRefNonNullable;
  /**
   * The source selector.
   */
  selector?: ZoneSelector;
  /**
   * The token key for key or slice selection. In an authored rule this may be a dynamic key, resolved from the active store before each transfer; direct mutations carry the resolved literal.
   */
  key?: StateChannelRefNonNullable;
  /**
   * Insert at the first position rather than the last.
   */
  insertFirst?: boolean;
  /**
   * A streamDraw site for random selection; absent for other selectors.
   */
  draw?: StateChannelRefNonNullable;
  /**
   * How many tokens move in this one transfer, 1..MaxTransferCount, each selected afresh from what remains (a five-card deal is one mutation); a key selection moves exactly one, and a slice selection moves the keyed token's whole tail (its count is 1). Absent, one token moves. In an authored rule it may be a value the rule computes, read every firing and refused when the source holds fewer tokens.
   */
  count?: StateInteger;
};

/**
 * Writes a position into a vector cell of a euclidean space: one expression per dimension, each evaluated in the space's units and quantized by its scale.
 */
export type StateTransformVectorPoint = {
  $type?: "point";
  /**
   * The target vector cell or slot, in a euclidean space.
   */
  into: string;
  /**
   * One expression per dimension of the target's space, in order.
   */
  from: ExpressionProgramNonNullable2[];
};

/**
 * Writes one value into every cell of a board whose bit is set in a cell-set mask read from a state cell: the way a set built from $board:mask and the and/or/xor/not/shift/image expression ops lands back on the board. The one board-writing form for every topology of at most 64 cells; a wider topology has no transform of its own and composes through per-cell rules instead.
 */
export type StateTransformWriteSet = {
  $type?: "writeSet";
  /**
   * The board row, over a topology of at most 64 cells.
   */
  row: StateChannelRefNonNullable;
  /**
   * The integer row the cell-set mask is read from.
   */
  set: StateChannelRefNonNullable;
  /**
   * The cell of that row, or null for its slot cell: a literal cell key, or any dynamic key spelling a write accepts (a binding token, a registered key family, an expression key, or a $cell:<row>:<key> indirection).
   */
  setKey?: StateChannelRefNonNullable;
  /**
   * The value written to every masked cell.
   */
  value?: number;
};

/**
 * Opt-in observation policy. Null readers means public; an empty list means authority only. Row and cell policies intersect. Replica-tier authorities remain fully trusted.
 */
export type StateVisibility = {
  /**
   * Canonical authenticated principal tokens; no seat or peer identity comes from the request payload.
   */
  readers?: string[] | null;
  /**
   * What an observer who may read the row learns about the cells it may not.
   */
  hidden?: HiddenCells;
  /**
   * A keyed text row whose cell texts are principal tokens admitted beside Readers: the live audience a rule widens by writing a token (a showdown reveals a hand) or narrows by clearing one. Either list alone, or both, keeps the row private; neither makes it public.
   */
  readersFrom?: string | null;
  /**
   * Gets a value indicating whether the policy admits the public observer: no reader list of either kind.
   */
  isPublic?: boolean;
};

export type StringList = (string | null)[];

export type StringListNullable = (string | null)[];

export type SynthFilter = "LowPass" | "BandPass" | "HighPass";

export type SynthOscillator = "Pulse" | "Saw" | "Triangle" | "Sine" | "Noise" | "Dust";

export type SynthPatchDocument = {
  schema?: string | null;
  name?: string | null;
  oscillator?: SynthOscillator | null;
  dutyThousandths?: number | null;
  polynomial?: number | null;
  attackFrames?: number | null;
  decayFrames?: number | null;
  sustainThousandths?: number | null;
  releaseFrames?: number | null;
  pitchMillihertz: number;
  sweepMillihertzPerFrame?: number | null;
  vibratoDepthMillihertz?: number | null;
  vibratoRateMillihertz?: number | null;
  durationFrames?: number | null;
  pitchFromCueArgument?: boolean;
  filter?: SynthFilter | null;
  filterCutoffMillihertz?: number | null;
  filterResonanceThousandths?: number | null;
};

export type TableRow = {
  /**
   * The row's stable name.
   */
  name: string;
  /**
   * The referenced document's file path.
   */
  source: string;
  /**
   * The SHA-256 hex64 of the referenced document's canonical bytes.
   */
  hash: string;
};

export type TextFontCatalogDefinition = {
  defaultFont: string;
  fonts: (TextFontDefinition | null)[];
};

export type TextFontDefinition = {
  name: string;
  source: string;
  hash: string;
  codePointRanges: (string | null)[];
  characters?: string | null;
  pixelSize?: number | null;
  distanceRange?: number | null;
  faceIndex?: number | null;
  padding?: number | null;
  columns?: number | null;
};

export type TextRunDocument = {
  /**
   * The run's text (whitespace / unmapped code points advance the pen without a glyph).
   */
  text: string;
  /**
   * The run's anchor centre on the host surface (workbench space).
   */
  position: DocumentVector3;
  /**
   * The run plane's orientation (local +X advance, +Y ascent, +Z the relief normal).
   */
  rotation: DocumentQuaternion;
  /**
   * The world height of one em, in the creation's own (pre-placement) units.
   */
  emHeight: number;
  /**
   * The glyph extrude half-depth — the relief the slab straddles the surface by (null = DefaultDepth).
   */
  depth?: number | null;
  /**
   * engrave (Subtraction — a carved recess) or emboss (Union — proud relief); null = emboss.
   */
  mode?: string | null;
  /**
   * The palette slot the letters shade with (null = 0).
   */
  material?: number | null;
  /**
   * The world text catalog font name; null selects that catalog's default font.
   */
  font?: string | null;
  /**
   * The greedy word wrap width, in the creation's own units (null = only explicit line feeds break lines). Must be positive when present.
   */
  maxWidth?: number | null;
  /**
   * left, center, or right — how lines position against the block's widest line (null = left).
   */
  align?: string | null;
  /**
   * Extra advance after every glyph, in em units (null = 0; negative tightens).
   */
  tracking?: number | null;
  /**
   * A multiplier on the font's line height for the baseline step between lines (null = 1).
   */
  lineSpacing?: number | null;
  /**
   * The shape the run rides, or null for a run placed in creation space. A riding run's Position/Rotation are in that shape's unit-local frame: scaled by the shape's scale, then rotated and translated with it, so the run stays on the surface as the shape resizes.
   */
  shapeId?: number | null;
  /**
   * Which line of the block Position marks, one of AnchorNames: baseline (the first line's baseline, the default), capTop, capMiddle (the middle of the capitals, first line's cap top to last line's baseline), top, middle or bottom (the text box's ascent and descent), from the font's own metrics.
   */
  anchor?: string | null;
};

export type TilingFamily = "Triangular" | "Kagome" | "TruncatedSquare" | "Rhombitrihexagonal" | "TruncatedHexagonal" | "ElongatedTriangular" | "TruncatedTrihexagonal" | "Penrose";

/**
 * One authored direction of a discrete LatticeTopology: the (X, Y, Z) cell step a neighbour walk, ray, or leaper offset takes, and the case-sensitive token a rule or $board:/$match: channel names it by. X/Y are the topology's own planar axes (a Grid's column/row, a Hex's q/r); Z is a Box's layer step and must be zero on every other kind.
 */
export type TopologyDirection = {
  /**
   * The direction's token — dot-free, distinct within the topology, matched case-sensitively.
   */
  name: string;
  /**
   * The signed planar column step.
   */
  x: number;
  /**
   * The signed planar row step.
   */
  y: number;
  /**
   * The signed layer step; zero except on a Box.
   */
  z?: number;
};

/**
 * A friendlier name for one point-group element, resolved by Element alongside its canonical signed-axis spelling (ElementName always answers the canonical form).
 */
export type TopologyElementAlias = {
  /**
   * The alias token a rule or console verb may use instead of Element.
   */
  name: string;
  /**
   * The canonical element name (a ElementName value) this alias resolves to.
   */
  element: string;
};

export type TopologyWrap = "None" | "X" | "Y" | "Both";

export type VectorMetric = "Cosine" | "Euclidean";

/**
 * One term of a Mix: a vector operand with an integer weight.
 */
export type VectorTerm = {
  /**
   * The vector operand.
   */
  from: string;
  /**
   * The integer weight in [-1000, 1000] and non-zero.
   */
  weight: number;
};

export type VolumeDensityStopDocument = {
  density: number;
  color: string;
};

export type VolumeDocument = {
  kind: string;
  position: DocumentVector3;
  rotation: DocumentQuaternion;
  halfExtent: DocumentVector3;
  ramp: (VolumeDensityStopDocument | null)[];
  parent?: string | null;
  axis?: number | null;
  width?: number | null;
  speed?: number | null;
  seed?: number | null;
  steps?: number | null;
  intensity?: number | null;
  extinction?: number | null;
  pulseAmplitude?: number | null;
  pulseFrequency?: number | null;
  intensityLane?: number | string | null;
  enabled?: boolean;
  coverage?: number | null;
  softness?: number | null;
  scatter?: number | null;
  spread?: number | null;
  fade?: number | null;
  noiseScale?: number | null;
  noiseDepth?: number | null;
  phase?: number | null;
  /**
   * Whether the family is supported.
   */
  isKnownKind?: boolean;
};

export type WindowMonoid = "Sum" | "Min" | "Max" | "MinMax" | "Summary";

export type WorldAddonMemoryWatch = {
  /**
   * The engine screen-surface index hosting the watched machine.
   */
  screen: number;
  /**
   * The first bus address to watch.
   */
  address: number;
  /**
   * The byte-range length, 1..8 (a watch's changed-value payload is a single zero-extended i64 lane on the wire, so a range wider than 8 bytes has nowhere to carry its value and is refused).
   */
  length: number;
};

export type WorldAddonRow = {
  /**
   * The addon's identifying name — unique within the definition; used by console verbs and logging.
   */
  name: string;
  /**
   * The WASM module file path, resolved beside the document that authors the row (WorldDocumentPaths); existence and hash verification are the run path's job.
   */
  modulePath: string;
  /**
   * The full content integrity pin (sha256/{64 lowercase hex}). Required — a guest whose module is unpinned makes the state it touches depend on a file on disk, which is a determinism hole before it is a security one.
   */
  hash: string;
  /**
   * The per-tick fuel budget before a deterministic halt.
   */
  fuel: number;
  /**
   * Whether the addon starts enabled.
   */
  enabled: boolean;
  /**
   * The addon's manifest — what it asks for, as data (see WorldCapabilityRequest): a designation only, never authority. Deny by default holds regardless of what this names, and so does the converse — this is the left half of requests ∧ grants, so a hold the manifest never names materializes no handle and the guest can never reach it (see Server.WorldAddonRuntime). Null/empty means the row asked for nothing and therefore reaches nothing. Reviewed by an operator before mounting, or by the runtime's own loud mount-time line naming exactly which requested pairs the settled grant table (the permissive seed plus any Grants row already applied) honors for this addon's principal right now, which it withholds, and which it holds beyond the manifest.
   */
  requests?: WorldCapabilityRequest[] | null;
  /**
   * The addon's machine-memory watch rows (the fifth event family — see WorldAddonMemoryWatch): declared alongside Requests, materializing only where the settled grant table also holds Observe/screen:<n> with an event budget for the watched screen (the same requested ∧ granted rule every other capability here already enforces). Null/empty means no watches.
   */
  memoryWatches?: (WorldAddonMemoryWatch | null)[] | null;
  /**
   * The instance-revision token: any change from what a currently-mounted guest was prepared under means fresh guest instantiation (a clean reset to the module's initial state), even when every other field is unchanged. NOT promised monotonic: world.undo and a whole-document load legitimately move it backward (configuration undo, not time travel — the pre-undo guest's memory is not part of the document and is never restored), while an author driving it forward is expected to increment with checked overflow so a wrapped value can never alias an earlier revision. Defaults to 0.
   */
  revision?: number;
};

export type WorldAdjacency = {
  /**
   * This document's stable name for the edge.
   */
  name: SafeName;
  /**
   * A global persisted destination naming the neighbouring authority. The seam is a standing read: it sees across to the neighbour while something runs it and starts it only when the destination starts for reads (Starts); a body that crosses starts it as any traveller's arrival does.
   */
  destination: string;
  /**
   * The reciprocal adjacency row in the destination document.
   */
  counterpart: string;
  /**
   * The invisible source-side ownership boundary.
   */
  boundary: WorldAdjacencyBoundary;
  /**
   * The authored failure treatment.
   */
  unavailable?: WorldAdjacencyUnavailable;
  /**
   * Optional declared channel pressed once on the body after the engine applies the failure treatment. Use a kit action on this channel for authored sound, animation, state, or other feedback; ownership safety never depends on the binding.
   */
  onUnavailable?: string | null;
  /**
   * The maximum number of live bodies and outstanding reservations admitted through this border at once, or null to use the destination population's remaining capacity — the same policy Capacity gives portal furniture. A full border refuses the current attempt immediately; it never queues.
   */
  capacity?: number | null;
  /**
   * How long this edge may go without a delivered neighbour refresh before the world calls the link dropped — the authored threshold behind the linkEstablished/linkDropped world event family and the $link:<name> reserved rule channel (LinkPrefix). Authored in seconds — a physical unit, so a world's SimulationRateHz can change without silently retuning the window — and compiled per document through AdjacencyLivenessGraceTicks, exactly the population.reconnectGraceSeconds idiom. 0 (the default) disables liveness sensing for this edge outright: no link edge is emitted for it and $link: reads 0 forever, so a world authoring none is unchanged. Per row, not per world: each seam carries its own tolerance. A world whose rate is 0 has no tick mapping for a positive value (see CompiledTickDuration), which reads as never dropped.
   */
  livenessGraceSeconds?: number;
  /**
   * An authored non-negative minimum ownership deadband in world units. The runtime still derives its contact/vertical safety threshold and uses the larger value; authoring this can widen a seam but never weaken its safety floor. Reciprocal rows must agree.
   */
  hysteresis?: number;
  /**
   * How a presentation of this world shows a seat that crossed the edge. Absent is Joined.
   */
  presentation?: WorldAdjacencyPresentation;
};

export type WorldAdjacencyBoundary = {
  /**
   * The boundary rectangle's center in this world's coordinates.
   */
  center: DocumentVector3;
  /**
   * The outward heading, in degrees (0 = +Z, 90 = +X). It also fixes the rectangle's own right axis, which is the yaw's horizontal right whatever the pitch — so on a face lying flat, where the heading contributes nothing to the outward direction, this is the rectangle's roll about the vertical and the arrival turn it gives the seam is still counterpartYaw - thisYaw - 180 (MapVector). An untwisted seam therefore authors its two yaws 180 degrees apart whether it stands as a wall or lies flat as a floor.
   */
  outwardYawDegrees: number;
  /**
   * The outward elevation, in degrees (+90 = +Y, -90 = -Y).
   */
  outwardPitchDegrees: number;
  /**
   * The full span along the boundary's local right axis.
   */
  width: number;
  /**
   * The full span along the boundary's local up axis.
   */
  height: number;
};

export type WorldAdjacencyPresentation = "Joined" | "Apart";

export type WorldAdjacencyUnavailable = "Closed";

export type WorldAdmissionArrival = "Visitor" | "Session";

export type WorldAdmissionEntry = {
  /**
   * The trusted key's own id domain — a lowercase-hex SHA-256 fingerprint (64 characters). For Vouches this must be PublicKey's own fingerprint (a root is self-certifying). For SignsDirectly it names the domain namespace this individual is pinned under, which need not equal their own key's hash. For FederatedAuthority it is not a key id at all: it names the authenticated source-authority namespace, or AnyAuthority for any authority that completes the federation handshake. For OAuth it is the exact HTTPS issuer.
   */
  domain: string;
  /**
   * The trusted identity proof this row accepts.
   */
  mode: WorldAdmissionTrustMode;
  /**
   * What a peer verified under this entry is minted, INSTEAD OF the blanket Control/all every admitted peer used to receive unconditionally. Empty (never null) is a legitimate authored choice: a verified-but-granted-nothing identity, admitted onto the connection table and able to hold a socket open, but unable to submit anything the grant table would honor.
   */
  grants: WorldAdmissionGrant[];
  /**
   * The platform user id this entry pins, required for SignsDirectly and refused for Vouches (a root vouches for every subject its two-hop chain resolves, never one named here). OAuth requires an exact subject within its issuer, never a wildcard. Absent pins no subject.
   */
  subject?: string | null;
  /**
   * Exactly ecdsa-p256-sha256, the only signing algorithm enabled by the admission door's mandatory attestation-v1-base profile, required for a keyed row. Sealing algorithms and optional signing extensions are refused by document validation. OAuth and federated-authority rows are keyless and author none.
   */
  algorithm?: string | null;
  /**
   * The pinned key's actual SubjectPublicKeyInfo bytes, base64-encoded, required for a keyed row — carried alongside the id because offline verification needs the real bytes, never a fetch (docs/architecture/worlds.md, "Signed attestation": consulting the issuer at verification time is a ruled-out design). OAuth and federated-authority rows author none.
   */
  publicKey?: string | null;
  /**
   * How much of this world's document a peer verified under this entry receives (see WorldDisclosureTier). Absent resolves to Presentation, so a projection-only wire is the default and nothing has to be edited to stay closed. Replica is reachable only by authoring it.
   */
  disclosure?: WorldDisclosureTier | null;
  /**
   * Which federated arrival kind this row authorizes (Visitor or Session). Absent authorizes both.
   */
  admits?: WorldAdmissionArrival | null;
  /**
   * The host:port at which the authority this row names is reached, on a row that names one authority namespace (SignsDirectly, whose Subject is the namespace, or FederatedAuthority with an exact Domain). It is the one place this world learns where another authority is reached for a traveller's way back (ReachedAt): a way back to a world on another host dials only an endpoint a row vouches for, never one a traveller's record supplies, and the authority answering there must still prove the namespace. Absent, a traveller whose way back leads to that authority takes its door's fallback.
   */
  endpoint?: string | null;
};

export type WorldAdmissionGrant = {
  /**
   * The capability minted.
   */
  capability?: WorldCapability;
  /**
   * The subject it scopes to; null means the body this admission assigns, resolved by SubjectFor once that index is known. An authored template cannot name a body index — the door runs before the population picks one — so a row that must follow the admitted body omits its subject.
   */
  subject?: GrantSubject | null;
  /**
   * Whether the mint is exclusive.
   */
  exclusive?: boolean;
  /**
   * The untrusted-principal per-tick dispatch budget — required by the live grant door on a Drive/Observe row, and on an untrusted Mutate/section:<name> row, exactly as for any other Peer/Addon grant; an admission entry that omits it on such a row mints a row the door refuses at admission time.
   */
  budget?: number | null;
  /**
   * The untrusted-principal per-tick event-push budget for an Observe row over an event-bearing subject.
   */
  eventBudget?: number | null;
  /**
   * The verb-scoped narrowing beneath a Mutate/section:<name> row — required by the live grant door on an untrusted principal's such a row (an absent mask there is refused rather than read as full reach).
   */
  kindMask?: MutationKindMask;
};

export type WorldAdmissionTrustMode = "SignsDirectly" | "Vouches" | "FederatedAuthority" | "OAuth";

export type WorldAim = {
  /**
   * The aim's id, unique within the section, which rules and marks name it by.
   */
  id: string;
  /**
   * The aim holds for a body while this reads positive; a binding keyed $body reads the body's own cell. While it holds, the body's seat sends its aim with its input.
   */
  when: BindableScalar;
  /**
   * How far along the aim it looks for a surface, in metres; positive.
   */
  reach: number;
  /**
   * Where a creation rests where the aim lands, or null for an aim that only names what it meets.
   */
  rest?: WorldAimRest | null;
};

export type WorldAimRest = {
  /**
   * The creation rested; an empty name rests none.
   */
  creation: string;
  /**
   * The placement the creation stands like, whose yaw, scale and solidity it takes; else Current when that shows the same creation; else the creation's first placement.
   */
  like?: string | null;
  /**
   * A placement the creation stands like when it shows the same creation.
   */
  current?: string | null;
  /**
   * Degrees added to the template's yaw, or the yaw itself while OwnYaw reads positive.
   */
  yawDegrees?: BindableScalar;
  /**
   * The uniform scale; zero or less takes the template's.
   */
  scale?: BindableScalar;
  /**
   * The lattice's pitch on X, Y and Z, in metres; a component at or below zero leaves that axis free.
   */
  pitch?: BindableScalar[] | null;
  /**
   * Whether the position snaps to the lattice and the yaw to AngleStepDegrees.
   */
  snap?: BindableScalar;
  /**
   * The angle the yaw snaps to, in degrees.
   */
  angleStepDegrees?: BindableScalar;
  /**
   * Whether the creation stands on the surface it rests on rather than on the lattice's height.
   */
  surface?: BindableScalar;
  /**
   * A placement whose own frame and faces the creation snaps against in place of the world lattice: its faces, flush and centre within half the finer horizontal pitch, else its lattice of the same pitch.
   */
  reference?: string | null;
  /**
   * While this reads positive, YawDegrees is the yaw itself, kept when the placement it was taken from is gone.
   */
  ownYaw?: BindableScalar;
};

/**
 * Which placement an aim's edit acts on.
 */
export type WorldAimTarget = "Aimed" | "Current";

/**
 * WHERE a placeable thing rides — the one shared pose-target vocabulary a placeable WorldCamera and a placeable WorldSpeaker both consume through the SAME resolver, distinct from HOW the thing looks at or emits from that pose (a WorldCameraProgram, a feed). The $type string is the JSON discriminator; a new anchor kind is a new derived record plus its JsonDerivedTypeAttribute line.
 */
export type WorldAnchor = WorldAnchorEntity | WorldAnchorEntityPart | WorldAnchorPlacement | WorldAnchorGroup | WorldAnchorSeat | WorldAnchorRecentSpeaker | null;

/**
 * Rides one population entity's ROOT pose — a walking avatar's whole-body position and orientation.
 */
export type WorldAnchorEntity = {
  $type?: "entity";
  /**
   * The 0-based entity index, bounded by the world's authored population capacity.
   */
  index: number;
};

/**
 * Rides one entity look's authored part pose rather than its whole-body root. The active look publishes the mapping from PartId to its packed transform slot; the slot remains an engine detail.
 */
export type WorldAnchorEntityPart = {
  $type?: "entityPart";
  /**
   * The 0-based entity index.
   */
  index: number;
  /**
   * The ordinal, case-sensitive part identifier published by the entity's active look.
   */
  partId: string;
};

/**
 * Rides the smoothed CENTROID of a set of population entities — the establishing-shot anchor. Also publishes each active member's bounding sphere, which a camera program's FitGroup fits the view to. A group has no facing, so its orientation resolves to identity.
 */
export type WorldAnchorGroup = {
  $type?: "group";
  /**
   * The 0-based entity indices in the set, or null for the whole live population (every active entity). Each index is validated against the authored population capacity.
   */
  indices: Int32List | null;
  /**
   * The exponential smoothing rate (per second) the centroid, and a group fit's slide across the view, ease at (validated positive and finite) — seeded un-smoothed on first resolve so a camera does not fly in from the origin.
   */
  smoothRate: number;
};

/**
 * WHERE a placeable thing rides — the one shared pose-target vocabulary a placeable WorldCamera and a placeable WorldSpeaker both consume through the SAME resolver, distinct from HOW the thing looks at or emits from that pose (a WorldCameraProgram, a feed). The $type string is the JSON discriminator; a new anchor kind is a new derived record plus its JsonDerivedTypeAttribute line.
 */
export type WorldAnchorNonNullable = WorldAnchorEntity | WorldAnchorEntityPart | WorldAnchorPlacement | WorldAnchorGroup | WorldAnchorSeat | WorldAnchorRecentSpeaker | null;

/**
 * Rides a placement INSTANCE's stamped transform — a creation stamped into the world by reference (the same placement-reference shape CreationCameraDocument uses), optionally narrowed to one of its own authored shapes rather than the stamp's root.
 */
export type WorldAnchorPlacement = {
  $type?: "placement";
  /**
   * The referenced Id (must resolve).
   */
  placementId: string;
  /**
   * The referenced creation's ShapeDocument.Id to ride, or null for the placement's own stamped root transform.
   */
  shapeId: number | null;
  /**
   * The prototype the placement must show (ShownPrototypeId) for the anchor to resolve, or null to resolve whatever it shows: a thing that belongs to one of the creations a responding row swaps between rides the row only while the row shows it.
   */
  showing?: string | null;
};

/**
 * Rides the body that most recently spoke (see OverlayPredicate.Speaking), at its root or a named part; resolves nothing until something has spoken.
 */
export type WorldAnchorRecentSpeaker = {
  $type?: "recentSpeaker";
  partId?: string | null;
};

/**
 * Rides a local seat's avatar — the body the seat perceives as its own, so possession follows — at its root or at a named part. Numbernull is the enclosing seat scope (the seat a HUD frame or view is being resolved for), an explicit number is 1-based. Presentation-only: a camera or speaker on this anchor is resolved per seat.
 */
export type WorldAnchorSeat = {
  $type?: "seat";
  number?: number | null;
  partId?: string | null;
};

export type WorldArrivalAnchors = "Seats" | "Refuse";

export type WorldArrivalFallback = "Anchor" | "Refuse";

export type WorldArrivalSpread = {
  /**
   * The least distance, in metres, between an arrival's foot and any standing body's, strictly positive.
   */
  spacing: number;
  /**
   * The farthest from the anchor, in metres, an arrival is placed. Absent, eight spacings (DefaultRadiusSpacings): 144 points, room for about a hundred arrivals standing a spacing apart. The disc may hold at most MaximumPoints points, which keeps an admission's search finite.
   */
  radius?: number | null;
};

export type WorldArrivals = {
  /**
   * The spawn points arrivals anchor at, cycled by arrival ordinal, each arrival facing its anchor's yaw; absent, WithoutSpawns says where an arrival anchors.
   */
  spawns?: (string | null)[] | null;
  /**
   * Spreads arrivals over the golden sunflower about the anchor (WorldArrivalSpread); absent, the anchor is the only point an arrival is offered.
   */
  spread?: WorldArrivalSpread | null;
  /**
   * Offers only a point where a body of the seat kit stands: lifted its step height it is clear of every solid, and walkable ground the contact field proves lies under it no deeper than the kit settles onto (its ground snap or step height, and the contact skin). The arrival is set down on that ground, so it never starts inside the floor. A seat kit with no collider, or a world with no contact field, has nothing to test, and every point stands. Absent (false), a point is offered at the anchor's own height whatever lies there.
   */
  ground?: boolean;
  /**
   * What an arrival does when no point offered qualifies: Anchor (the default) is placed at its anchor anyway, Refuse is refused admission.
   */
  fallback?: WorldArrivalFallback;
  /**
   * Where an arrival anchors when Spawns is absent: Seats (the default, and what a world with no arrivals block gets) at the seats' spawns (bodies.seatSpawns, or bodies.seatPose), cycled by arrival ordinal, or at the world's origin when it seats no one locally; Refuse refuses every remote join by name, since the world admits no visitors. Authoring Refuse beside Spawns is refused.
   */
  withoutSpawns?: WorldArrivalAnchors;
  /**
   * The body indices a visitor takes, in the order it takes them, each a distinct peer body within the capacity, at least bodies.networkPlayers of them; they are held for visitors alone, so no census stand-in, inhabitant, companion or autonomous traveler takes one. A world that keys a pool by the bodies its players hold (a torch or a handheld each) names them, so every visitor holds a body the pool serves. Absent, a visitor takes the lowest free peer body and no body is held for visitors. Which body a visitor takes never moves where it arrives.
   */
  bodies?: number[] | null;
};

export type WorldAttention = "Unobserved" | "Glimpsed" | "Watched" | "Occupied";

export type WorldAudioCue = {
  /**
   * The published engine token or rule-emitted cue name.
   */
  event: string;
  /**
   * The referenced Name the cue voices (must resolve).
   */
  patchId: string;
  /**
   * Where the cue sounds: PlacementAtSite (spatial, at the event's world position — the shimmer's audio twin; events with no derivable site fall back to the listener), PlacementListener (UI feedback — rides the listener pose, so distance 0 renders full gain and the mixer's on-top-of-listener pan hold centers it), or emitter:<name> (sounds from the named speaker's resolved pose and support radius).
   */
  placement: string;
  /**
   * The cue's voice gain in thousandths (1000 = unity), or null for unity. Bounded by MaxLevel × 1000 — the shared audio gain ceiling in the cue table's integer unit.
   */
  gainThousandths?: number | null;
};

export type WorldAudioDefaults = {
  /**
   * The master gain the mix path applies over every emitter (1 = unity), bounded by MaxLevel.
   */
  masterGain: number;
  /**
   * The audible support radius a point emitter coalesces to when its row declares no attenuation/radius.
   */
  defaultSpeakerRadius: number;
  /**
   * The falloff curve a point emitter coalesces to: CurveSmoothstep or CurveLinear.
   */
  defaultCurve: string;
  /**
   * The presence slew bound a bed coalesces to when it declares none.
   */
  defaultBedFadeSeconds: number;
  /**
   * The listener policy: ListenerFocus (the active view camera's pose listens), seat<n> (that seat's view camera), or a declared camera name — so a stage or museum world can pin its listener without touching the runtime.
   */
  listener: string;
  /**
   * Gets the cue table. The absence-coalesce lives in the accessor for the same reason Elements's does.
   */
  cues: (WorldAudioCue | null)[];
};

export type WorldAutonomyCadence = {
  /**
   * How often the body's physics/motion program advances.
   */
  motionSeconds?: number;
  /**
   * How often its selected producer refreshes steering. The most recent image is reused between refreshes.
   */
  steeringSeconds?: number;
  /**
   * The cadences a body takes while it stands far from everyone (WorldAutonomyFar), or null for a kit whose bodies keep one cadence wherever anyone stands.
   */
  far?: WorldAutonomyFar | null;
};

export type WorldAutonomyFar = {
  /**
   * The distance in metres to the nearest body a human occupies beyond which the body is far.
   */
  beyond: number;
  /**
   * How often a far body's motion program advances; at least the kit's MotionSeconds.
   */
  motionSeconds?: number;
  /**
   * How often a far body's producer refreshes steering; at least the kit's SteeringSeconds.
   */
  steeringSeconds?: number;
};

export type WorldAvatarAdmission = {
  /**
   * The policies, tried in order until one installs.
   */
  policies: WorldAvatarPolicy[];
  /**
   * The bound every installed kit's move speed and speed envelope is clamped into, or null for none. A held multiplier (a sprint) multiplies after the clamp, as it does for the world's own kits.
   */
  speed?: MotionScalarEnvelope | null;
  /**
   * The tallest collider an installed kit may stand, metres, or null for no bound. A collider cannot be clamped without parting it from the look drawn about it, so a taller one fails the policy and the next is tried.
   */
  height?: number | null;
  /**
   * The widest collider radius an installed kit may have, metres, or null for no bound, held as Height is.
   */
  radius?: number | null;
  /**
   * The world's own look a restyled module's wearers wear, which Restyle needs.
   */
  restyle?: string | null;
  /**
   * The world's own exported avatar a substituted module's wearers wear, or null for the world's default seat kit and its own look assignment.
   */
  substitute?: string | null;
};

export type WorldAvatarExport = {
  /**
   * The avatar's name, unique among the world's exports.
   */
  name: string;
  /**
   * The kit a body wearing the avatar is born in.
   */
  kit: string;
  /**
   * The look a body wearing the avatar is born in.
   */
  look: string;
  /**
   * Every kit the avatar wears, or null for Kit alone.
   */
  kits?: (string | null)[] | null;
  /**
   * Every look the avatar wears, or null for Look alone.
   */
  looks?: (string | null)[] | null;
  /**
   * The state.body registers the avatar's kits, looks and selectors read, or null for none.
   */
  registers?: (string | null)[] | null;
};

export type WorldAvatarPolicy = "Accept" | "Restyle" | "Substitute";

export type WorldBackendPreference = "auto" | "directx" | "vulkan";

/**
 * Where a bar hangs: a viewport edge and how far in from it. Every bank anchored to the same edge and inset shares one frame — their plates are laid out together on one pitch grid and the nearest plate of the whole group sits at the inset — so a nested crossbar is five banks on one anchor, and a strip with side columns is three groups on three.
 */
export type WorldBindingBarAnchor = {
  /**
   * The viewport edge.
   */
  edge?: BindingBarEdge;
  /**
   * The gap between that edge and the nearest plate edge of everything anchored here, in button pitches — the same ruler every plate position uses. Along the other axis the group is centered.
   */
  inset?: number;
};

export type WorldBindingBarAuthoring = {
  /**
   * The physical controls this bar shows, by input source id (gamepad.buttonSouth, mouse.button1, …) — the same vocabulary a binding entry's sources speak, every id validated against the engine's input-source catalog, unique, at most MaxSlots. A layout's bank places these; one it does not place is not shown on that bank.
   */
  slotSet: (string | null)[];
  /**
   * The stacked banks — at least one, at most MaxBanks, unique ids, each naming a page the composed binding profile actually declares. List order is draw order.
   */
  banks: (WorldBindingBarBank | null)[];
  /**
   * Whether the bar is shown when no live override hides it.
   */
  enabled?: boolean;
  /**
   * Whether the bar draws the atlas text it composes — a badge whose icon row carries a Label (LB/RB, LT/RT, LS/RS, the menu trio, the exotics), the active page's name under the modifier indicators, and a chord hint's label. false drops every label-content badge outright and leaves a purely pictographic bar: every plate, the glyph-content badges (the d-pad arrows and the face-position marks), the bound actions' icons, and the modifier indicators all still draw.
   */
  text?: boolean;
  /**
   * Whether the bar draws the modifier indicator row on its anchor line — one plate per modifier the composed profile carries (declared rows plus every chord/held token the compiler synthesizes), lit while held. false drops the row and leaves the slot clusters alone. While the row draws, it places every chord member, so every command chord can show as a hint; without it a hint shows only for a chord whose members are all in SlotSet.
   */
  modifiers?: boolean;
  /**
   * Whether the modifier row (and the chord hints it places) keeps to the modifiers the binding document DECLARES in its modifiers section — the page-holding triggers an author named — and leaves out the implicit modifier the compiler mints for every raw source a chord or held row names (a bare key, a mouse button, a shoulder). false draws every one. It shapes only what Modifiers draws, so it does nothing while that is off.
   */
  declaredModifiersOnly?: boolean;
  /**
   * Whether the bar names the active page under its anchor while Text is on; false keeps every badge label and chord hint and drops only the page's name.
   */
  pageLabel?: boolean;
  /**
   * Whether a slot with no bound act on its bank's page should not render at all, rather than drawing the disabled tier-0 plate. A player's own BindingBarPreferences.HideUnbound overrides this.
   */
  hideUnbound?: boolean;
  /**
   * The opacity every joined seat's bar renders at while two or more seats are joined — the split-screen quieting lever, multiplied into each bank's own alpha; 1 keeps multi-seat bars fully opaque.
   */
  multiSeatAlpha?: number;
  /**
   * The state row a slot's icon resolves through, spelled state.<row> — the row's CELL KEY is the bound row's id when it authors one, else its action (command or channel; a dotted command name therefore needs an id, since a cell key holds no dot), and its value is an icons name. The engine holds no action-to-icon vocabulary of its own: the association is ordinary authored state, so it is written, read, and MUTATED like any other state (world.state.cell.set) — a spell minted at runtime gets its icon by writing a cell, never by reshaping the document. null resolves no slot icons at all; a key the row does not carry simply draws no icon.
   */
  iconRow?: string | null;
  /**
   * The bar's layouts by name — a crossbar, a strip, whatever an author adds next — each a whole WorldBindingBarLayout.
   */
  layouts?: {
    [k: string]: WorldBindingBarLayout | null;
  } | null;
  /**
   * The name of the layout drawn when LayoutCell is absent or names none.
   */
  layout?: string | null;
  /**
   * A text state cell, state.<row>.<key>, whose value names the live entry of Layouts; a value naming none falls back to Layout. Ordinary state: a chord, a wheel sector, or the console switches the bar's whole shape by writing the cell.
   */
  layoutCell?: string | null;
  /**
   * A text state cell, state.<row>.<key>, whose value picks the bar's model: single draws one bar — the active page, in the first authored bank's place, swapping in place as a chord is held or released or a context group switches the page; any other value (or no cell) draws every bank the live layout places, the active one at full alpha and the rest as wings. The active page never changes the model. Ordinary state, flipped the same way LayoutCell is.
   */
  modelCell?: string | null;
  /**
   * The bar's visibility condition over presentation facts, or null for always.
   */
  visible?: OverlayPredicateNullable | null;
};

export type WorldBindingBarBank = {
  /**
   * The bank's stable id — its mutation address and its key in every layout's bank table.
   */
  id: string;
  /**
   * The BindingPageDefinition.Id this bank renders — validated to exist somewhere in the composed binding profile. A context overlay (a board's) replaces only the pages it declares, so a page no bank names can be active: it renders in the first bank whose page the same held modifiers select. The board's resting page takes the resting page's bank, the pages it leaves to the player stay in their own banks, and the bar's layout and model stay as the seat set them.
   */
  pageId: string;
  /**
   * This bank's opacity when it is NOT the seat's currently active page.
   */
  alpha: number;
  /**
   * This bank's opacity when it IS the seat's currently active page; null draws fully opaque (1.0) while active.
   */
  activeAlpha?: number | null;
};

export type WorldBindingBarBankPlacement = {
  /**
   * The placed tables, in order.
   */
  pieces: (WorldBindingBarPiece | null)[];
  /**
   * Where this bank hangs, or null to share the layout's anchor (and so its frame: the pieces then nest against the other banks there).
   */
  anchor?: WorldBindingBarAnchor | null;
};

export type WorldBindingBarLayout = {
  /**
   * The plate tables by name — a cross, a strip, a column — each authored once and placed by the banks' pieces as many times as the layout needs.
   */
  tables?: {
    [k: string]: (WorldBindingBarSlotPlacement | null)[] | null;
  } | null;
  /**
   * Where each bank sits and what it shows, by bank id. A bank with no row here is not drawn in this layout.
   */
  banks?: {
    [k: string]: WorldBindingBarBankPlacement | null;
  } | null;
  /**
   * Where the bar's own anchor (the modifier row, page label, chord hints) hangs, and the anchor every bank without its own shares.
   */
  anchor?: WorldBindingBarAnchor | null;
  /**
   * The slot-plate size at most: the writer shrinks it so every anchor group fits its seat region, and a seat's stored bar scale multiplies it.
   */
  buttonSize?: number | null;
  /**
   * The badge's offset as a fraction of ButtonSize — each plate's badge takes its own signed multiples of it (Badge).
   */
  glyphOffsetRatio?: number | null;
  /**
   * The badge's size as a fraction of ButtonSize.
   */
  glyphSizeRatio?: number | null;
  /**
   * The modifier indicator's plate half-extent, in button sizes.
   */
  modifierHalfRatio?: number | null;
  /**
   * The modifier indicators' pitch, in button sizes.
   */
  modifierSpacingRatio?: number | null;
  /**
   * The modifier badge's half-extent, as a fraction of the modifier plate half.
   */
  modifierGlyphRatio?: number | null;
  /**
   * The page label's glyph-cell height, as a fraction of the modifier plate half.
   */
  labelCellRatio?: number | null;
  /**
   * The page label's glyph-cell floor, px.
   */
  labelCellMinPx?: number | null;
  /**
   * The page label's drop below the anchor, as a fraction of the modifier plate half.
   */
  labelGapRatio?: number | null;
  /**
   * A chord-hint line's glyph-cell height, as a fraction of the modifier plate half.
   */
  hintCellRatio?: number | null;
  /**
   * A chord-hint line's glyph-cell floor, px.
   */
  hintCellMinPx?: number | null;
  /**
   * The chord-hint line pitch, as a fraction of the hint cell height.
   */
  hintLineStepRatio?: number | null;
  /**
   * The hint stack's lift above the anchor, as a fraction of the modifier plate half.
   */
  hintBaseGapRatio?: number | null;
};

export type WorldBindingBarPiece = {
  /**
   * The key of a table in the layout's tables.
   */
  table: string;
  /**
   * The displacement, [x, y] in button pitches (x right, y up); null is none.
   */
  at?: number[] | null;
  /**
   * A badge direction for every plate of this piece, overriding the table rows'; see Badge. null keeps each row's own.
   */
  badge?: number[] | null;
};

export type WorldBindingBarSlotPlacement = {
  /**
   * The physical control's input source id (a slotSet member).
   */
  source: string;
  /**
   * Pitches right of the anchor (negative = left).
   */
  x: number;
  /**
   * Pitches above the anchor (negative = below).
   */
  y: number;
  /**
   * Where the plate's physical-button badge sits, [x, y] as signed multiples of the layout's glyph offset: +1 right / up, −1 left / down, 0 centered. A plate in a cluster points its badge outward — a d-pad's up button badges up, its left button left — so the badge never lands on a neighbour. null is the up-right corner, [1, 1].
   */
  badge?: number[] | null;
};

export type WorldBindingOverlay = {
  /**
   * The overlay's stable id — its mutation address (unique within the definition; carries no meaning beyond identity).
   */
  id: string;
  /**
   * The overlay binding document merged into the composed mapping.
   */
  document: BindingProfileDocument;
  /**
   * The on-screen bar policy carried with this binding layer; null carries no policy on this layer, so bar resolution falls through to the world-authored policy, and to Absent (no bar drawn) when neither an identity nor the world authors one.
   */
  bindingBar?: WorldBindingBarAuthoring | null;
  /**
   * The condition this layer composes under; null always composes it (today's behavior). Reuses StateCondition's field convention rather than a second reading of "compare a state cell" — the same state/key/comparison/value shape a placement's own response facet speaks. Re-evaluated whenever the routed definition changes, never per frame.
   */
  when?: WorldPlacementResponseConditionStateConditionNullable | null;
};

/**
 * How a tabletop board binding treats an illegal move — the author's choice per table, engine-side and game-agnostic: the judge that computes Verdict is authored per world, and this field only decides what the engine itself does once that verdict refuses.
 */
export type WorldBoardEnforcement = "Record" | "Return";

export type WorldBodiesDefaults = {
  localSeats?: number | null;
  seatActivation?: SeatActivationPolicy[] | null;
  networkPlayers?: number;
  defaultPeerSource?: IntentSource;
  seatSpawns?: (string | null)[] | null;
  distribution?: WorldDistribution | null;
  peerVariation?: WorldPopulationVariation | null;
  seatVariation?: WorldPopulationVariation | null;
  peerColors?: WorldSequenceNullable | null;
  capacity?: number | null;
  reconnectGraceSeconds?: number;
  capacityRow?: string | null;
  disclosure?: WorldObserverDisclosure | null;
  scale?: string | null;
  sleepAfterSeconds?: number;
  seatPose?: WorldSeatSpawnPose | null;
  localTimeRate?: string | null;
  movingBodies?: number | null;
  arrivals?: WorldArrivals | null;
  reconnect?: WorldReconnect | null;
};

export type WorldBodyContactMode = "Overlap" | "Solid";

export type WorldBodyContactPolicy = {
  /**
   * The most sweep candidates inspected for one solid body. Must be at least MaxPairsPerBody.
   */
  candidateBudget?: number;
  /**
   * The most body contacts incident to one body in a tick. It also sizes the rigid contact registry: a rigid body carries at most this many body contacts plus its surface contact, so no admitted contact is ever dropped for want of room.
   */
  maxPairsPerBody?: number;
  /**
   * The rigid solver's substeps per tick: each runs a velocity integration, a biased solve, a position integration and an unbiased relax over every contact, and the contact softness is formed at the substep width.
   */
  rigidSubstepCeiling?: number;
  /**
   * Below this speed (world units/second) of its fastest point, the centre's linear speed plus its angular speed times its bounding radius, a supported rigid body counts toward the resting hold window (RigidRestHoldSeconds). It scales with each body's live scale, so a long piece turning slowly about its centre stays awake while its ends still move. Non-negative.
   */
  rigidRestSpeed?: number;
  /**
   * How long a rigid body must stay under the rest speed while supported before the resting latch actually closes — long enough that crossing a contact skin's noise band for one tick never freezes a body mid-roll. Non-negative.
   */
  rigidRestHoldSeconds?: number;
  /**
   * The fraction of a rigid body's own bounding radius its solved motion may depart from the motion its contact probe certified before a guard sweep re-certifies it against the static field: a smaller fraction guards more often. Strictly positive.
   */
  rigidSubstepTravelFraction?: number;
  /**
   * The floor (world units) under that departure bound, independent of RigidSubstepTravelFraction — guards a body whose collider is small enough that the fraction alone would derive a near-zero bound. It is also the travel of the support a sleeping body is woken within. Strictly positive.
   */
  rigidSubstepMinimumTravel?: number;
  /**
   * Below this closing speed (world units/second), a rigid contact restitutes at zero rather than its pair's coefficient, so two bodies at rest never micro-bounce. Non-negative; small enough that a real strike is unaffected.
   */
  rigidPairRestitutionSpeed?: number;
  /**
   * The contact spring frequency in hertz, clamped by the solver to one eighth of the substep rate. Non-negative; zero authors no soft push.
   */
  contactHertz?: number;
  /**
   * The contact spring's damping ratio, dimensionless and non-negative.
   */
  contactDampingRatio?: number;
  /**
   * The maximum penetration push-out speed, in metres per second. Non-negative; zero authors no push-out bias.
   */
  contactSpeed?: number;
};

/**
 * How a rule-triggered body designation chooses its target.
 */
export type WorldBodyDesignationKind = "Body" | "Clear" | "Point";

export type WorldCamera = {
  /**
   * The camera's stable name — the handle a View screen / layout slot samples by.
   */
  name: string;
  /**
   * The independent local motion, aim, and lens axes.
   */
  rig: WorldCameraProgram;
  /**
   * The offscreen render width in pixels.
   */
  renderWidth: number;
  /**
   * The offscreen render height in pixels.
   */
  renderHeight: number;
  /**
   * What the camera rides, or null for the world reference frame (or for Anchors to decide).
   */
  anchor?: WorldAnchor | null;
  /**
   * Ranked anchor candidates, first holding wins each frame — a portrait camera that rides the speaking character while they speak and the seat's own avatar otherwise. Refused beside Anchor; a single unconditional anchor is Anchor.
   */
  anchors?: (WorldCameraAnchorCandidate | null)[] | null;
};

export type WorldCameraAnchorCandidate = {
  /**
   * What the camera rides while this candidate wins.
   */
  anchor: WorldAnchorNonNullable;
  /**
   * The condition, evaluated for the seat the view is resolved for.
   */
  when?: OverlayPredicateNullable | null;
};

export type WorldCameraAutoFirstPerson = {
  /**
   * Whether automatic pull-in is the author's default.
   */
  enabled: boolean;
  /**
   * Maximum constrained room for entry.
   */
  entryDistance: number;
  /**
   * Continuous constrained time before entry.
   */
  entrySeconds: number;
  /**
   * Minimum open room for exit, greater than entry.
   */
  exitDistance: number;
  /**
   * Continuous clear time before exit.
   */
  exitSeconds: number;
};

export type WorldCameraBoom = {
  /**
   * The closest requested orbit distance.
   */
  minimum: number;
  /**
   * The farthest requested orbit distance.
   */
  maximum: number;
  /**
   * Distance removed by one positive input unit.
   */
  step: number;
};

export type WorldCameraClock = "World" | "Wall";

export type WorldCameraHistory = "Kept" | "None" | "Trail";

/**
 * An authored camera program — the ordered op list a rig resolves through every frame.
 */
export type WorldCameraProgram = {
  /**
   * The stable name a Blend op selects this program by.
   */
  name: string;
  /**
   * The instruction-set version.
   */
  version: string;
  /**
   * The selected ops, in authored evaluation order.
   */
  operations: WorldCameraProgramOpList;
  /**
   * The camera's optical scatter override; absent inherits the world.
   */
  bloom?: CameraBloom | null;
  /**
   * What temporal history the view keeps while this program frames it; absent keeps the view's own (Kept).
   */
  history?: WorldCameraHistory | null;
  /**
   * The trail the view leaves while this program frames it with Trail; absent, the view leaves none and keeps its history as Kept does.
   */
  trail?: WorldCameraTrail | null;
  /**
   * The shade program every surface the view shows wears while this program frames it (a see-through look, a debug view, a photo mode's grade); absent, each surface wears its own material's.
   */
  shade?: ShadeReference;
  /**
   * How Shade meets each material's own program: laid over it (the default, Wrap), or replacing it.
   */
  shadeMode?: SdfShadeOverride | null;
  /**
   * The clock the program moves on over time; absent, the world's (World).
   */
  clock?: WorldCameraClock | null;
};

/**
 * One instruction in an authored camera program's ordered op list — the presentation-side pose algebra bodyMotionPrograms established for sim-side movement, promoted to cameras: an authored rig is an ordered list of these trivial ops rather than a bespoke closed motion/aim union, so a new camera behavior is authored data, never new engine code. This is the AUTHORING vocabulary only: Puck.World.Client.WorldCameraRigCompiler translates it to Puck.SdfVm.Views.SdfCameraOp and resolves each frame's bindings and subject poses, and Puck.SdfVm.Views.SdfCameraProgramEvaluator — which parses no document — walks the result. Floats throughout; presentation carries no fixed-point burden.
 */
export type WorldCameraProgramOp = WorldCameraProgramOpAnchor | WorldCameraProgramOpOffset | WorldCameraProgramOpLookAt | WorldCameraProgramOpOrbit | WorldCameraProgramOpPath | WorldCameraProgramOpDynamics | WorldCameraProgramOpClampPitch | WorldCameraProgramOpFieldOfView | WorldCameraProgramOpBlend | WorldCameraProgramOpSelectProgram | WorldCameraProgramOpFirstPerson | WorldCameraProgramOpClearance | WorldCameraProgramOpFitGroup | WorldCameraProgramOpCut | null;

/**
 * Establishes the CURRENT subject — the pose Offset/Orbit place the eye relative to, and LookAt aims along the facing of when it names no subject of its own. Also re-seeds the eye at the resolved subject's own position (the "first person" default before any Offset/Orbit runs). At most one per program, and it must be the first operation when present; a program that omits it starts from Reference implicitly.
 */
export type WorldCameraProgramOpAnchor = {
  $type?: "anchor";
  /**
   * The subject to resolve.
   */
  subject: WorldCameraSubject;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Evaluates two other authored programs by name and linearly interpolates their resolved eye, target, and field of view — the whole document's camera-program table (every cameras[].rig plus views.seatRig/views.programs) is the namespace A/B resolve against. At most one per program; refused when it would create a reference cycle.
 */
export type WorldCameraProgramOpBlend = {
  $type?: "blend";
  /**
   * The program resolved at Weight 0.
   */
  a: string;
  /**
   * The program resolved at Weight 1.
   */
  b: string;
  /**
   * The blend weight in [0, 1] — a literal, or a state binding.
   */
  weight: BindableScalar;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Clamps the effective pitch the NEXT Orbit op resolves with (its authored Pitch plus any live seat delta) to [MinPitch, MaxPitch]. At most one per program; must precede the Orbit op it governs. A joined seat's own views.seatControl band already clamps its LIVE delta before this ever runs — this op exists for a program with no seat behind it (a named camera orbiting a state-bound pitch).
 */
export type WorldCameraProgramOpClampPitch = {
  $type?: "clampPitch";
  /**
   * The minimum pitch, radians.
   */
  minPitch: number;
  /**
   * The maximum pitch, radians.
   */
  maxPitch: number;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Keeps a seat's chase eye in the room: the seat probes the static geometry and the framed body along the boom each frame and places the eye on a spring arm eased on the program's Dynamics. It shortens the boom along its own heading, rises it toward the seat's up by at most MaxRise when no level boom stands far enough out, and migrates the look target toward CloseTargetOffset as the boom compresses. Two capabilities only the engine has are offered: cutting away the walls between an eye the body put beyond them and the body (Cutaway), and fading the framed body in this seat's own view (FadeStart to FadeEnd). How a world trades them is authored: a program per treatment, chosen by a SelectProgram. A program without this op passes the eye through. At most one per program; read only by a seat framing its own body. Every parameter is a literal or a state.<row>[.<key>] binding. Distances are full-size metres, scaled by the framed body's live scale; angles are radians.
 */
export type WorldCameraProgramOpClearance = {
  $type?: "clearance";
  /**
   * One keeps the body solid: the eye stays out of the body (its collider and drawn shapes), a boom that no rise clears goes up and over at MaxRise, a target inside geometry skips ObstructedTargetSkin, and the near plane cuts away the geometry between the eye and the body. Zero keeps the room: the eye stays level and short of every wall, at least MinimumBoom out where the room allows.
   */
  cutaway: BindableScalar;
  /**
   * The radius of the sphere the eye keeps clear of geometry and, under Cutaway, of the body.
   */
  eyeRadius: BindableScalar;
  /**
   * The nearest the eased eye's centre comes to geometry along the boom: a sudden obstruction cuts the eye in to here at once and the ease carries it the rest of the way.
   */
  surfaceSkin: BindableScalar;
  /**
   * The most the boom rises above the rig's own elevation, in [0, π/2].
   */
  maxRise: BindableScalar;
  /**
   * The shortest boom the eye keeps where the room allows it, rising if it must; a nearer wall takes precedence. Zero holds none.
   */
  minimumBoom: BindableScalar;
  /**
   * The boom length at which the body starts to fade from this seat's view.
   */
  fadeStart: BindableScalar;
  /**
   * The boom length at which the body is hidden; no less than FadeStart never fades it.
   */
  fadeEnd: BindableScalar;
  /**
   * The boom fraction below which the target migrates.
   */
  closeTargetStartFraction: BindableScalar;
  /**
   * The boom fraction at which the target reaches CloseTargetOffset.
   */
  closeTargetFullFraction: BindableScalar;
  /**
   * How far short of the body's nearest surface a cutaway's near plane stops.
   */
  nearMargin: BindableScalar;
  /**
   * How far short of a hit the probe reports the room.
   */
  retractionSkin: BindableScalar;
  /**
   * How far out along the boom the sweep starts when the target is inside geometry, past a shell such as a portal frame round the pivot; zero never skips.
   */
  obstructedTargetSkin: BindableScalar;
  /**
   * The target the look migrates to as the boom compresses, in the axes of the preceding LookAt's target offset, which must name a subject; absent keeps the rest target.
   */
  closeTargetOffset?: DocumentVector3;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Cuts the view just past the Surface-th surface its centre ray crosses: the seat walks the ray from the eye through the static geometry it holds and clears a volume about the line of sight, from the eye to the far side of that surface plus Skin, Radius wide at the eye and widening by Spread a metre, so every wall before it is seen through where it crosses the line of sight while the ground beside the line and everything outside the volume draws as usual. The cut holds the wall it focuses while the ray still crosses that wall, so running and turning keep it steady: it takes another wall only when its wall leaves the line (no crossing within Hold of where the wall stood) or the surface number changes, and every such change eases on the program's Dynamics. With fewer surfaces on the line than asked for, it cuts past the last one; with none, or a surface number below one, it cuts nothing. The geometry seen through is the static field the client holds; what stands behind a wall draws only as the authority discloses it. At most one per program; read by a seat's camera (its chase rig, a camera mode's program, or a held framing's). Every parameter is a literal or a state.<row>[.<key>] binding. Distances are metres.
 */
export type WorldCameraProgramOpCut = {
  $type?: "cut";
  /**
   * The surface the cut lies past, counted from the eye: one is the first wall, rounded to the nearest whole number.
   */
  surface: BindableScalar;
  /**
   * How far past the surface's far side the cleared volume reaches, so the surface's own back is not drawn edge-on.
   */
  skin: BindableScalar;
  /**
   * The farthest the centre ray is walked; a wall beyond it is never cut.
   */
  reach: BindableScalar;
  /**
   * How far the focused wall's far side may move along the ray between two frames, past what the eye's own travel explains, and still be the same wall.
   */
  hold: BindableScalar;
  /**
   * The cleared volume's radius about the line of sight at the eye, in metres.
   */
  radius: BindableScalar;
  /**
   * The radius the cleared volume gains a metre along the line of sight: zero clears a cylinder, and with a zero Radius a positive spread clears a cone whose circle on the screen holds its size at every depth.
   */
  spread: BindableScalar;
  /**
   * The field of view, in radians, the view is heading to (a zoom's stored target, .$target), which the residency is asked to make ready with the cut's own goal before the view eases onto them; absent leads with the drawn field of view.
   */
  leadFieldOfView?: BindableScalar;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Sets the second-order response the resolved eye/target boom eases through. Read by the caller after resolving a frame — never affects the resolved pose itself. At most one per program.
 */
export type WorldCameraProgramOpDynamics = {
  $type?: "dynamics";
  /**
   * The referenced dynamics row name; must resolve.
   */
  row: string;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Sets the rendered vertical field of view, radians — a literal, or a state.<row>[.<key>] binding so a world rule can pull focus or frame a moment (decisions in the sim, framing in presentation). At most one per program.
 */
export type WorldCameraProgramOpFieldOfView = {
  $type?: "fieldOfView";
  /**
   * The field of view.
   */
  fieldOfViewRadians: BindableScalar;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Authors the seat's first-person destination and eased transition. The eye point is in the reference body's local axes at full size. Active may bind state: zero requests third person, one first person; an explicit player choice overrides it. The caller applies live body scale and view-local hiding.
 */
export type WorldCameraProgramOpFirstPerson = {
  $type?: "firstPerson";
  /**
   * The eye in the avatar's local frame.
   */
  eyePoint: DocumentVector3;
  /**
   * The authored view request, a literal or state binding in [0, 1].
   */
  active: BindableScalar;
  /**
   * The duration of a complete eased move.
   */
  transitionSeconds?: number;
  /**
   * The head shell radius within which the own stamp is hidden.
   */
  hideRadius?: number;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Fits the view to the group the camera is anchored on (Group) so every member's body stays inside the frame: the caller places the eye on the view axis the program chose, at the smallest distance from its aim point at which each active member's bounding sphere (its position plus its collision extent at its live scale, widened by Margin) lies inside the frustum at the view's aspect. The fit is closed form each frame, from the members' positions as the frame draws them. The frame opens at once, so a member never waits outside the view, and closes at CloseRate, so it does not pump as fighters pass one another. The program picks the orientation (an offset or orbit places the eye in the direction it should look from, and a look-at aims it); the distance those ops author is replaced by the fit. At most one per program; inert for a camera not anchored on a group. The fit holds a member in view while the distance stays within MaximumDistance and, when MaximumFieldOfView is authored, the lens within it; a group wider than both allow leaves its outermost members outside the view.
 */
export type WorldCameraProgramOpFitGroup = {
  $type?: "fitGroup";
  /**
   * The metres added to every member's radius, so the frame leaves that much room round each body.
   */
  margin?: number;
  /**
   * The nearest the eye stands to the aim point, so a lone or close group is not framed tighter than this.
   */
  minimumDistance?: number;
  /**
   * The farthest the eye stands from the aim point; absent, no limit.
   */
  maximumDistance?: number | null;
  /**
   * The widest vertical field of view the fit may open the lens to once the eye stands at MaximumDistance; absent, the lens stays the program's own.
   */
  maximumFieldOfView?: number | null;
  /**
   * The fastest the frame closes, as the fraction of its current size it sheds each second; absent, it closes at once.
   */
  closeRate?: number | null;
  /**
   * Whether the aim point slides across the view to the middle of the group's extent, so a lone outlier is framed with the others rather than at the edge; false keeps the aim point the program chose. The slide eases at the group anchor's own smoothing rate.
   */
  centre?: boolean;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

export type WorldCameraProgramOpList = (WorldCameraProgramOp | null)[];

/**
 * Sets the aim target.
 */
export type WorldCameraProgramOpLookAt = {
  $type?: "lookAt";
  /**
   * The subject to look at, or null to look along the current subject's own forward axis from the eye, at FocusDistance.
   */
  subject: WorldCameraSubjectNullable | null;
  /**
   * An offset from the resolved Subject's pose; ignored when Subject is null.
   */
  targetOffset?: DocumentVector3;
  /**
   * Whether TargetOffset uses world axes rather than the subject's own.
   */
  worldAxes?: boolean;
  /**
   * The finite target distance along the current subject's forward axis, used only when Subject is null. Zero supplies the direction alone.
   */
  focusDistance?: number;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Places the eye at an offset from the current subject's pose.
 */
export type WorldCameraProgramOpOffset = {
  $type?: "offset";
  /**
   * The offset.
   */
  value: DocumentVector3;
  /**
   * Whether Value uses world axes rather than the subject's own.
   */
  worldAxes?: boolean;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Orbits the eye about its pivot. Yaw and Pitch are live-bindable like FieldOfView's field of view: a seat rig whose yaw reads a state cell turns the CAMERA when that cell changes — look behind is state.look.behind flipping between 0 and π — while the seat's facing (what steering and movement resolve against) is untouched, because the facing never includes the rig's offsets.
 */
export type WorldCameraProgramOpOrbit = {
  $type?: "orbit";
  /**
   * The finite positive orbit distance.
   */
  distance: number;
  /**
   * The orbit heading in radians, as a literal, a numeric state binding, or keys on a clock that turn along the shorter arc.
   */
  yaw: BindableAngle;
  /**
   * The orbit tilt in radians, as a literal, a numeric state binding, or keys on a clock.
   */
  pitch: BindableAngle;
  /**
   * The world-axis offset from the current subject's origin to the pivot.
   */
  pivotOffset?: DocumentVector3;
  /**
   * Whether a seat's live look turns this orbit, adding to its yaw and pitch. False holds the orbit at its authored angles while the seat looks around, for a framing the rules aim (a lock-on that keeps the eye behind the body, facing its target).
   */
  look?: boolean | null;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Establishes the CURRENT subject at a point sampled from a named curves row by arc-length fraction, and re-seeds the eye there — the same subject-seeding role Anchor plays, so at most one of the two may appear in a program, and when present this must be the first operation. The sampled subject's orientation faces the curve's own heading at that point, level unless FollowSlope tilts it along the curve's three-dimensional tangent. A following Offset with WorldAxes: false (the default) rotates its offset into that tangent frame, and a following LookAt with no subject of its own looks ahead along it; a following Orbit pivots at the traveling point but resolves its own yaw/pitch as literal world-frame angles regardless of the tangent — it never reads the subject's orientation. A dollied eye is path + LookAt + FieldOfView; a dollied pivot is path + Orbit with an authored yaw that already accounts for the curve's own heading. Composes with Dynamics's boom follower untouched. Carries no rate field: a constant-rate dolly binds Fraction to a state row carrying the advance trait (base + rate·ticks) rather than duplicating a rate spelling here.
 */
export type WorldCameraProgramOpPath = {
  $type?: "path";
  /**
   * The referenced curves row name; must resolve.
   */
  curve: string;
  /**
   * The curve's arc-length fraction to sample, in [0, 1] for an open row (values outside clamp) or unrestricted for a closed row (values wrap) — a literal, or a state binding.
   */
  fraction: BindableScalar;
  /**
   * Whether the subject also pitches with the curve's slope, so a following LookAt looks ahead along the three-dimensional tangent and an Offset rides the tilted frame. Omitted or false, the subject stays level, facing the curve's heading.
   */
  followSlope?: boolean | null;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * Evaluates exactly one of several other named programs, chosen by a live key — the state-driven counterpart of Blend's two-way continuous mix: a rule-advanced integer row selects a whole framing outright rather than easing toward one, so a document can drive which of N stations a single camera program shows without a per-frame console override. The winning program's eye, target, field of view, and dynamics response pass through unchanged (no lerp). At most one per program; refused when it would create a reference cycle.
 */
export type WorldCameraProgramOpSelectProgram = {
  $type?: "selectProgram";
  /**
   * The selecting value — a literal, or (the intended use) a state.<row>[.<key>] binding — rounded to the nearest whole number and matched against Cases.
   */
  key: BindableScalar;
  /**
   * The candidate programs, keyed by Value. At most one case per value.
   */
  cases: (WorldCameraSelectCase | null)[];
  /**
   * The program resolved when no case's value matches Key.
   */
  default: string;
  /**
   * Gets this op's authored $type token — the one spelling a refusal, a read-back, and the document all use.
   */
  opcode?: string | null;
};

/**
 * One SelectProgram candidate: the program named by Program wins when the op's key rounds to Value.
 */
export type WorldCameraSelectCase = {
  /**
   * The matching key value.
   */
  value: number;
  /**
   * The candidate program's name — the same blend namespace Blend resolves against (every cameras[].rig, plus views.seatRig/views.programs).
   */
  program: string;
};

/**
 * The subject an Anchor/LookAt op resolves against — the closed "what a camera program can key off" vocabulary. A subject that names a thing drawn in the world (Placement, Entity, Seat) is a WorldAnchor spelled as a subject (AsAnchor), resolved every frame by the one resolver every anchor reads (Puck.World.Client.WorldAnchorPoses), so a program frames it where the frame draws it: a body at its interpolated pose, a row that rides a body, shifts or turns at its presented root, a shape at its animated pose.
 */
export type WorldCameraSubject = WorldCameraSubjectReference | WorldCameraSubjectPlacement | WorldCameraSubjectEntity | WorldCameraSubjectSeat | WorldCameraSubjectWorldPoint | WorldCameraSubjectBoundPoint | null;

/**
 * A world-space point whose axes are each a literal or a state.<row>[.<key>] binding, read from the state mirror every frame as presented (eased between ticks), so a program aims at something the rules place: a locked target, a point between two bodies. A $body key reads the body the program frames.
 */
export type WorldCameraSubjectBoundPoint = {
  $type?: "boundPoint";
  /**
   * The x axis, in metres.
   */
  x: BindableScalar;
  /**
   * The y axis, in metres.
   */
  y: BindableScalar;
  /**
   * The z axis, in metres.
   */
  z: BindableScalar;
};

/**
 * Rides a body by its population index where the frame draws it: its drawn root, or a part its look publishes (Entity, EntityPart). A camera that rides or frames another body (a vehicle, a lift car, a companion that operates the camera) names it here.
 */
export type WorldCameraSubjectEntity = {
  $type?: "entity";
  /**
   * The 0-based entity index, bounded by the world's authored population capacity.
   */
  index: number;
  /**
   * The part id the body's look publishes, or null for its root.
   */
  partId?: string | null;
};

/**
 * The subject an Anchor/LookAt op resolves against — the closed "what a camera program can key off" vocabulary. A subject that names a thing drawn in the world (Placement, Entity, Seat) is a WorldAnchor spelled as a subject (AsAnchor), resolved every frame by the one resolver every anchor reads (Puck.World.Client.WorldAnchorPoses), so a program frames it where the frame draws it: a body at its interpolated pose, a row that rides a body, shifts or turns at its presented root, a shape at its animated pose.
 */
export type WorldCameraSubjectNullable = WorldCameraSubjectReference | WorldCameraSubjectPlacement | WorldCameraSubjectEntity | WorldCameraSubjectSeat | WorldCameraSubjectWorldPoint | WorldCameraSubjectBoundPoint | null;

/**
 * Rides a placement where the frame draws it: its live root and facing, or the named shape's animated pose (Placement).
 */
export type WorldCameraSubjectPlacement = {
  $type?: "placement";
  /**
   * The referenced Id (must resolve).
   */
  placementId: string;
  /**
   * The referenced creation's own shape to ride, or null for the placement's root.
   */
  shapeId?: number | null;
};

/**
 * The program's externally supplied reference pose: a named camera's own WorldAnchor, the picture's face a carried screen's camera runs against (Camera), or a seat rig's currently perceived body (the seat's own avatar, or a possessed camera body). Resolved outside the program and handed to it as the SdfAnchor the compiled rig receives every frame. A named camera that rides nothing and that no carry names has no reference to name (the validator refuses it there).
 */
export type WorldCameraSubjectReference = {
  $type?: "reference";
};

/**
 * Rides the body a seat perceives as its own, so possession follows (Seat), at its root or a part.
 */
export type WorldCameraSubjectSeat = {
  $type?: "seat";
  /**
   * The 1-based seat, or null for the seat the view is resolved for (seat 1 for a view no seat owns).
   */
  number?: number | null;
  /**
   * The part id the body's look publishes, or null for its root.
   */
  partId?: string | null;
};

/**
 * A fixed world-space point.
 */
export type WorldCameraSubjectWorldPoint = {
  $type?: "worldPoint";
  /**
   * The world-space position.
   */
  point: DocumentVector3;
};

/**
 * The trail a program that keeps Trail leaves.
 */
export type WorldCameraTrail = {
  /**
   * The share, from zero to one, of the colour that stood at a pixel the pixel keeps when it uncovers another surface.
   */
  strength: number;
  /**
   * The seconds in which that share halves.
   */
  halfLife: number;
};

/**
 * The coarse capability verbs a WorldGrant confers — the closed set the server checks a submission's Principal against at each write boundary. A genre world arrives as different data (new subjects, new sections), never a new capability.
 */
export type WorldCapability = "Drive" | "Observe" | "Control" | "Mutate" | "Edit" | "Operate";

export type WorldCapabilityRequest = {
  /**
   * The capability requested.
   */
  capability?: WorldCapability;
  /**
   * The subject requested.
   */
  subject?: GrantSubject;
};

export type WorldCapturePaletteEntry = {
  /**
   * The material's index — the manifest's census key. Author-chosen, unique within a row; not read against any other section's material table.
   */
  material: number;
  /**
   * The material's reference color, #RRGGBB or #RRGGBBAA (alpha ignored — the composed frame carries none).
   */
  color: string;
};

export type WorldCaptureRow = {
  /**
   * The stable name — the manifest's station field and the first part of the capture's generated name (CaptureName, <station>~<tick>). A CellName: dot-free, non-empty, free of the reserved character set, and free of ~.
   */
  station: CellName;
  /**
   * The exact simulation ticks (completed-tick coordinates, ascending, none repeated) this station arms a capture at. Capacity: MaxTicksPerRow.
   */
  ticks: number[];
  /**
   * The per-pixel census's material table — at least one entry, at most MaxPaletteEntriesPerRow, unique Material indices.
   */
  palette: (WorldCapturePaletteEntry | null)[];
  /**
   * The render-graph instance whose output the station captures, or null (the default) for the root, the frame the display shows. WorldInstance captures the SDF world before any views.post pass or the overlay is drawn over it, and a world camera's name (one not relative to a seat) captures that camera's view, which renders while a screen, a HUD frame or a probe export shows it.
   */
  instance?: string | null;
  /**
   * The index of the screen whose source the station captures, before any screen shows it: the source instance the screen reads, which a machine output, a producer or a probe source is. Mutually exclusive with Instance; null (the default) captures by instance.
   */
  screen?: number | null;
  /**
   * The number of frozen presentation frames to compose at the armed tick before capturing; zero captures normally. A positive count resets each contributing view's temporal history and advances only its sample index.
   */
  converge?: number;
};

export type WorldCapturesSection = {
  /**
   * The scheduled stations. Station names are unique ignoring case, since each names capture files; capacity MaxRows.
   */
  rows: (WorldCaptureRow | null)[];
  /**
   * The output directory every scheduled capture in this document writes into, and where manifest.json (the puck.parity.manifest.v1 document) is written whenever a capture ends, whether it produced a frame or a named refusal. Absent, the default, is a captures directory under the run's state root (--state-dir, else the per-user state directory), so a boot that names no directory writes nothing under its working directory; an authored relative path resolves beside the document (WorldDocumentPaths). A --capture-dir boot flag overrides either for a deployment run (the --state-dir pattern), so two backend legs of the same document can target sibling directories without two document copies.
   */
  directory?: string | null;
};

export type WorldCarry = {
  /**
   * The full-scale carry point, in the carrier's own body-local axes: a carried body's world pose tracks root + orientation·(Offset × Scale) every tick it stays attached.
   */
  offset: DocumentVector3;
  /**
   * The fraction of the carrier's own mass (its kit's OwnMass, scaled by its live Scale under the mass ∝ Scale³ law WorldRigid derives against) a body it picks up may weigh at most: a rigid body its scaled Mass, a walker its kit's scaled inertial mass. Non-negative; 1 (the default) admits a body up to the carrier's own mass.
   */
  maxCarryFraction?: number;
  /**
   * The greatest distance, in world units, between the carrier's and the target's positions body.carry admits. Must be strictly positive.
   */
  maxReach?: number;
};

export type WorldChannel = {
  /**
   * The channel's unique, non-empty name — the vocabulary key every binding, body.press, kit Actions entry, and the addon wire resolve against.
   */
  name: string;
  /**
   * The declared value shape: bipolar [-1, 1], unipolar [0, 1], or binary.
   */
  shape: ChannelShape;
  /**
   * The engine motion role this channel claims, or null for a composition channel.
   */
  role?: ChannelRole | null;
  /**
   * Whether this channel is a kit-composition trigger. Exactly one of Role or this must be set.
   */
  composition?: boolean;
  /**
   * The binary crossing threshold in [0, 1] raw units (binary channels only); null takes DefaultBinaryThreshold (One/2).
   */
  threshold?: number | null;
  /**
   * What the MoveAdvance/MoveStrafe pair is relative to when a binding row folds into it (see ChannelFrame); the two roles must declare the same frame, and every other channel leaves it at World. Omitted from a saved document at that default.
   */
  frame?: ChannelFrame;
  /**
   * Required units, sensitivity and limit for Relative channels; absent on levels.
   */
  relative?: WorldRelativeChannel | null;
};

export type WorldChannelSelection = {
  /**
   * Canonical logical names, including currently inactive actions.
   */
  channels: StringList;
  /**
   * Independent target-register reach.
   */
  registers?: number;
};

export type WorldClock = {
  /**
   * The clock's name, unique within the section.
   */
  name: string;
  /**
   * A tick clock's period, in seconds: a whole number of engine ticks (1/50400 s). Refused beside State.
   */
  periodSeconds?: number | null;
  /**
   * What one period reads as, in the units a key's time is authored in: a day that passes in twenty minutes and reads as twenty-four hours has a span of 24h. Absent reads as the period for a tick clock, as one for a state clock, and as the distance a view clock covers, so its keys are authored in metres past its near end.
   */
  spanSeconds?: number | null;
  /**
   * How far into its span a tick clock stands at engine tick zero, in SpanSeconds' units, in [0, span). Absent is zero. Refused on a state clock.
   */
  startSeconds?: number | null;
  /**
   * A state clock's Fixed or Int row. Refused beside PeriodSeconds.
   */
  state?: string | null;
  /**
   * An anchored clock's anchor: what a projection carries for a state clock it discloses, in place of the row. Refused in an authored document. An anchored clock carrying none reads no phase, as the state clock it stands for reads none while its row holds no number.
   */
  anchor?: WorldClockAnchor | null;
  /**
   * A view clock's measure of where the viewer stands. Refused beside State and PeriodSeconds.
   */
  view?: WorldClockView | null;
};

export type WorldClockAnchor = {
  /**
   * The engine tick the anchor stands at.
   */
  tick: number;
  /**
   * The phase at Tick, a whole turn being 2^64.
   */
  phase: number;
  /**
   * The row's stored raw base the curve accumulates over; zero for a clock held still.
   */
  base?: number;
  /**
   * The accumulation over Base, in raw units, as exact rational coefficients of a polynomial in the engine ticks elapsed since Tick, constant term first; absent for a clock held still.
   */
  curve?: (string | null)[] | null;
};

export type WorldClockView = {
  /**
   * The distance from Origin at which the phase reaches the end of the span, in metres; greater than From.
   */
  to: number;
  /**
   * The distance at which the phase leaves zero, in metres. Absent is zero.
   */
  from?: number;
  /**
   * The point distances are measured from. Absent is the world's origin.
   */
  origin?: DocumentVector3;
  /**
   * The direction distances are measured along, which need not be a unit vector: the viewer's offset from the origin projected on it, so a viewer behind the origin reads zero. Absent measures in every direction, the length of the offset.
   */
  axis?: DocumentVector3;
};

export type WorldCollider = WorldColliderSphere | WorldColliderCapsule | WorldColliderBox | WorldColliderFromCreation | null;

export type WorldColliderBox = {
  $type?: "box";
  /**
   * The positive half-extents.
   */
  halfExtents: DocumentVector3;
  /**
   * The body-local orientation.
   */
  rotation: DocumentQuaternion;
};

export type WorldColliderCapsule = {
  $type?: "capsule";
  /**
   * The body-local vector from the lower sphere center to the upper sphere center.
   */
  endpoint: DocumentVector3;
  /**
   * The capsule radius.
   */
  radius: number;
};

export type WorldColliderFromCreation = {
  $type?: "fromCreation";
  /**
   * The referenced Id.
   */
  prototypeId: string;
};

export type WorldColliderSphere = {
  $type?: "sphere";
  /**
   * The sphere radius.
   */
  radius: number;
};

export type WorldCollision = {
  /**
   * The contact qualities the world requires. An empty list permits analytic primitive contact; any declared requirement selects the SDF field.
   */
  requirements: WorldContactRequirement[];
  /**
   * The non-negative skin the solver keeps between a body and every surface (world units).
   */
  contactSkin: number;
  /**
   * The relaxation iteration count per tick, 0 to 8: the solver always runs at least one pass, and above 8 is a solver pathology, not a choice.
   */
  maxIterations: number;
  /**
   * The steepest surface a body still counts as standing on, 0 to 90 degrees. A contact whose normal leans further from the body's up axis than this pushes the body but never grounds it — the walkable-slope limit. A vertical face never grounds.
   */
  maxSlopeDegrees: number;
  /**
   * The finite-difference step field contact samples the surface normal with, in world units; 0 takes the evaluator's own default. Meaningful only when a requirement selects field contact.
   */
  gradientProbe: number;
  /**
   * Whether a body's surface hold may take any solid surface by default. A placement's own WorldPlacementGrip overrides this for the colliders it compiles; the field lattice's own terrain, which no placement row owns, has only this. false (the default) holds nothing.
   */
  defaultHold?: boolean;
  /**
   * The bounded body-overlap event policy. ABSENT takes Default; author maxPairsPerBody: 0 to disable body-pair events while retaining ordinary world contact.
   */
  events?: WorldCollisionEvents | null;
  /**
   * The bounded dynamic-body depenetration policy. ABSENT takes Default. This is independent of overlap events.
   */
  bodyContacts?: WorldBodyContactPolicy | null;
  /**
   * The world-space cell edge of the distance grid the solid field bakes its program into, so a query far from every surface reads a corner bound instead of marching the program; 0 (the default) bakes no grid and every query reads the exact program. A smaller cell tightens the bound and enlarges the grid. Meaningful only when a requirement selects field contact.
   */
  gridCellSize?: number;
};

export type WorldCollisionEvents = {
  /**
   * The most box-overlapping sweep candidates inspected for one body while discovering new overlaps; a body whose bounding box misses the searching body's is never charged. Must be at least MaxPairsPerBody.
   */
  candidateBudget?: number;
  /**
   * The maximum retained overlap-event degree of one body; zero disables collision begin/end sensing.
   */
  maxPairsPerBody?: number;
  /**
   * The maximum collision-begin relationships admitted in one authority tick. Existing relationships and their ends are not delayed.
   */
  beginBudget?: number;
};

export type WorldConsoleCommand = {
  /**
   * The command's namespaced name (debug.go), unique within the document and never a registered verb's.
   */
  name: string;
  /**
   * The help text the listing shows before the command's usage, or null.
   */
  help?: string | null;
  /**
   * The parameters, in argument order; a required one never follows an optional one.
   */
  parameters?: (WorldConsoleCommandParameter | null)[] | null;
  /**
   * The console lines the command submits, in order. A {name} placeholder takes a parameter's argument and {{/}} stand for literal braces; the first token, the verb, is literal.
   */
  lines?: (string | null)[] | null;
};

export type WorldConsoleCommandParameter = {
  /**
   * The parameter's name, which a line's {name} placeholder substitutes.
   */
  name: string;
  /**
   * What an argument for it must be.
   */
  kind?: WorldConsoleCommandParameterKind;
  /**
   * The argument a caller who omits it gets, written as it would be typed; null makes the argument required.
   */
  default?: string | null;
  /**
   * The admitted values of a Choice parameter, each one plain token; no other kind carries any.
   */
  values?: (string | null)[] | null;
};

export type WorldConsoleCommandParameterKind = "Text" | "Number" | "Integer" | "Choice" | "Body" | "Spawn";

export type WorldContactRequirement = "SmoothUnionContact" | "GradientDerivedUp";

/**
 * Samples a destination and a clearance point using the moving body's contact field. Via weights the clearance point's offset from the chord midpoint. Carry sets the fraction of commanded velocity on exit. Bind takes the sampled grip and Face turns to its normal.
 */
export type WorldContactTarget = {
  sample: BodyContactSample;
  direction: BodyContactDirection;
  depth: number;
  reach?: number;
  height?: number;
  via?: number;
  carry?: number;
  bind?: boolean;
  face?: boolean;
};

/**
 * How long a filled WorldPlacementContribution slot keeps the piece a federation partner put in it.
 */
export type WorldContributionTenure = "Presence" | "Endowed";

export type WorldControllerStateSlots = {
  /**
   * The row containing the machine id.
   */
  machineState: CellName;
  /**
   * The row containing the device id.
   */
  deviceState: CellName;
};

export type WorldCurveKnot = {
  /**
   * The knot's world position — X/Z are the planar curvature-solve inputs, Y the elevation the curve passes through at a grade continuous across the knot (see Compile). A DocumentVector3, the same spelling every other authored position in this document uses.
   */
  position: DocumentVector3;
  /**
   * The tangent direction, in radians, reduced to the canonical interval [-π, π] (a small validator slack absorbs float round-trip of a double π literal); the unit tangent is (cos, sin) in the XZ plane — the SAME facing convention SinCos and the engine's own facing path use, pinned once here: every consumer (the camera path op, the sim curve-follow target) reads this convention rather than re-deriving one. An angle outside the canonical interval is refused rather than normalized: FromDouble saturates a finite value outside its representable range instead of wrapping it, so silently accepting one would compile a direction unrelated to the authored angle.
   */
  tangentYaw: number;
  /**
   * The signed planar curvature at this knot, under the cross2(a, b) = a.X·b.Z − a.Z·b.X convention: positive curvature turns from the tangent toward +Z faster than toward −Z. Must fall within ±MaxCurvature. The segment leaving the knot reaches it, and so does the segment arriving unless IncomingCurvature is authored.
   */
  curvature: number;
  /**
   * The signed curvature the segment arriving at this knot reaches there, when it differs from Curvature; omitted, the curvature is continuous through the knot. An arc ending into a straight authors the arc's curvature here and zero as Curvature: the tangent stays continuous while the curvature jumps. Must fall within ±MaxCurvature.
   */
  incomingCurvature?: number | null;
};

export type WorldCurveRow = {
  /**
   * The row's stable name, unique within the section — the spelling every consumer's own curve reference resolves against.
   */
  name: string;
  /**
   * The curvature-first knots, in curve order, or null for a points row. An open curve needs at least two; a closed curve at least three; at most MaxKnots.
   */
  knots?: (WorldCurveKnot | null)[] | null;
  /**
   * Whether the last knot or point connects back to the first. Defaults to false (open).
   */
  closed?: boolean;
  /**
   * The positions the curve passes through, in curve order, or null for a knots row. The same counts as Knots apply, and consecutive points stand at least MinChordLength apart.
   */
  points?: DocumentVector3[] | null;
  /**
   * The points form's parameterization exponent in [0, 1]: 0 uniform, 0.5 centripetal, 1 chordal. Omitted, DefaultAlpha; a knots row authors none.
   */
  alpha?: number | null;
};

/**
 * Which slot of its template's region a dealt cell's child stands at.
 */
export type WorldDealSlots = "Free" | "Key";

export type WorldDecision = {
  /**
   * One to 32 uniquely named options, in deterministic tie-break order.
   */
  options: (WorldDecisionOption | null)[];
  /**
   * Positive exact engine-tick duration between reconsiderations. First evaluation is immediate.
   */
  periodSeconds: number;
  /**
   * Highest score or weighted choice.
   */
  mode?: WorldDecisionMode;
  /**
   * The common numeric kind, Int or Fixed; operands must match it.
   */
  scoreKind?: CellKindNonNullable;
  /**
   * Non-negative exact duration protecting a newly selected option from ordinary reconsideration.
   */
  commitmentSeconds?: number;
  /**
   * Non-negative score bonus for retaining the current eligible option and individual. In weighted mode it cannot revive a non-positive weight.
   */
  incumbentBonus?: number;
  /**
   * Authored seed combined with the world seed, rule name, binding key, and body generation.
   */
  seed?: number;
  /**
   * An optional rising-edge predicate that bypasses period and commitment. Losing eligibility also bypasses both.
   */
  interrupt?: ActionPredicateNullable2 | null;
  /**
   * Effects fired when an enabled decision first finds no choice, loses its choice, or its enclosing gate closes while a choice is held.
   */
  onNoChoice?: (ActionEffect | null)[] | null;
};

export type WorldDecisionMode = "HighestScore" | "Weighted";

export type WorldDecisionNeighbors = {
  /**
   * Inclusive spherical radius, in world units, from one Q48.16 unit through 1,000,000.
   */
  range: number;
  /**
   * Maximum inspected points per reconsideration, including self, rejected points, and an incumbent recheck.
   */
  candidateBudget: number;
  /**
   * Maximum candidates scored, from 1 through 32 and no greater than CandidateBudget.
   */
  maxCandidates: number;
  /**
   * Forward cone half-angle in (0,180]; coincident points are perceptible.
   */
  halfAngleDegrees?: number;
  /**
   * Whether candidates must pass the world's solid-field sight query.
   */
  requiresLineOfSight?: boolean;
  /**
   * Spend one inspection on the current individual first. If still perceptible and eligible, reserve one retained slot for it. A budget of one can spend all attention on the incumbent.
   */
  retainCurrent?: boolean;
};

export type WorldDecisionOption = {
  /**
   * The stable, non-empty option name.
   */
  name: CellName;
  /**
   * A numeric expression in the decision's score kind. Arithmetic failure makes this option ineligible for that reconsideration.
   */
  score: ExpressionProgramNonNullable2;
  /**
   * Effects fired when entering this option; may be empty for an inspection-only choice.
   */
  effects: (ActionEffect | null)[];
  /**
   * Eligibility predicate, or null for always eligible.
   */
  gate?: ActionPredicateNullable2 | null;
  /**
   * Optional bounded nearby-body expansion. Requires rule forEach; each and left identify the observer, right the candidate, only inside this option's gate, score, and effects. A different individual is a selection transition.
   */
  neighbors?: WorldDecisionNeighbors | null;
};

export type WorldDestination = {
  /**
   * The destination's own name — SafeName-shaped, unique within the section. A Destination facet resolves against this name (see WorldDefinitionValidator).
   */
  name: SafeName;
  /**
   * The Name of the references row this destination selects. Must resolve to an existing row — an undeclared name refuses by name. Never repeats Document itself: several destinations may select one reference differently.
   */
  reference: string;
  /**
   * How this destination's target instance is minted (see WorldDestinationDurability).
   */
  durability: WorldDestinationDurability;
  /**
   * Which scoped identity/generation this destination selects (see WorldDestinationScope). Absent resolves to Global — today's behavior, unchanged for every row authored before this member existed. Trailing member: the same widen-without-moving-existing-members shape WorldLatticeMedium's own remarks describe.
   */
  scope?: WorldDestinationScope;
  /**
   * Which group a Group row resolves through (see WorldGroupSelector). Required exactly when Scope is Group — a selector on any other scope, or a group scope with none, refuses by name (see WorldDefinitionValidator).
   */
  selector?: WorldGroupSelector | null;
  /**
   * Whether this world's standing reads of the destination start its world when none runs. A standing read is a link a world holds for as long as it runs, opened and closed by nothing: a followed row (WorldStateFollow), a sky view (View) and an adjacency's neighbour (WorldAdjacency). Absent, the neutral default, a standing read reads the destination only while something else runs it (a traveller's arrival, a door's or a screen's window, the host) and starts nothing, so starting a world never starts every world its links reach. A traveller's crossing and a window a world places start the destination whatever this says.
   */
  starts?: boolean;
};

export type WorldDestinationDurability = "ephemeral" | "persisted";

export type WorldDestinationScope = "user" | "group" | "global";

export type WorldDeviceProfile = {
  /**
   * The profile's name, unique within the world, which world.device-profile and a benchmark run select by.
   */
  name: string;
  /**
   * The text the driver's adapter name must contain, ignoring case, for the engine to select the profile on that adapter.
   */
  match: string;
  /**
   * The quality tier the profile runs as (Names): the world's render preset of that tier is its table unless Table authors the device's own, and the tier's indirect default applies where the table names none.
   */
  quality: QualityTier;
  /**
   * The most device memory the process admits on a discrete adapter, in mebibytes, where that is below the adapter's own budget less a tenth; absent leaves the device pool at the adapter's reading.
   */
  deviceMemoryMiB?: number | null;
  /**
   * The most host memory the process admits, in mebibytes, where that is below the machine's budget; absent leaves it. A unified-memory device states its one bar here, since its device segments lie in the host pool.
   */
  hostMemoryMiB?: number | null;
  /**
   * The device's own quality table: the levers it runs in place of the world's render preset of Quality, so each device meets its bar by the path it enables (its render scale, its distant shadow map's texels, its indirect tier, which sizes the irradiance volume and its caches). Absent runs the tier's preset.
   */
  table?: WorldQualityPreset | null;
  /**
   * The device's frame bar: the window size its frame time is judged at and the rate it must hold there. A host started with --frame-bar opens its window at this size, and a benchmark run judges its iterations against this rate's period. Absent where the world states no bar for the device.
   */
  frameBar?: WorldFrameBar | null;
  /**
   * What the device spends on each quantity the rule work sheet prices, as puck bench rules measured it there. Rule admission converts the sheet to time with each device's figures and holds the slowest device the world authors to the tick's rule budget (WorldRuleTimePricing); a device without figures is priced at the slowest calibrated device's, and says so.
   */
  rules?: RuleCostCalibration | null;
};

export type WorldDeviceSeating = "Explicit" | "SharedFirstSeat" | "SeparateGamepads";

export type WorldDigBounds = {
  /**
   * The box's least corner, in creation units.
   */
  min: [number, number, number];
  /**
   * The box's greatest corner, in creation units.
   */
  max: [number, number, number];
};

export type WorldDigBrush = {
  /**
   * The brush's name, which a seat's tool selects it by.
   */
  name: string;
  /**
   * The primitive: Sphere (its radius every component of Scale) or Box (half extents).
   */
  type: SdfSolidPrimitive;
  /**
   * The primitive's scale, in creation units.
   */
  scale: [number, number, number];
  /**
   * How far past the aimed surface, along the aim, a seat's tool centres the brush, in creation units; negative stands it out of the surface. The authority reads only the cell a stroke names.
   */
  depth?: number;
};

export type WorldDisclosureTier = "Frames" | "Presentation" | "Replica";

/**
 * The key light's distant shadow map: one more shadow map past the far cascade, with texels of its own, so ridges shadow walls hundreds of metres off without costing the near cascades precision. It draws only what stands still and holds what it drew while the light turns within TurnDegrees and the eye stays within an eighth of the reach of where it was centred, so it costs a frame nothing between those changes. A device's quality row chooses it (DistantShadows); a view's shadow quality halves its texels as it does the cascades'.
 */
export type WorldDistantShadows = {
  /**
   * The distance, in metres from the eye in every direction, the map covers: past the far cascade's reach and up to the far distance, within [1, 8192].
   */
  reach: number;
  /**
   * The texels along each side of the map at full shadow quality: a power of two from 256 through 4096. Its texel is about twice the reach over this.
   */
  texels: number;
  /**
   * The light turn, in degrees, a held map tolerates before it is drawn again: the most its shadows lag a moving sun by, within [0, 10]. Zero, the default, takes the engine's: the turn that moves the shadow of a caster as tall as the reach by a quarter of the penumbra the surface pass draws for it and a texel besides.
   */
  turnDegrees?: number;
  /**
   * The fewest frames one redraw is spread over, from 1 through MaxFrames: each draws a share of the casters, and the map the receivers read changes only once the last share lands. The world's shadows spread a redraw over more frames where its measured work asks.
   */
  frames?: number;
};

/**
 * A spatial region composed with the deterministic sequence that fills it.
 */
export type WorldDistribution = {
  /**
   * The region to fill.
   */
  region: WorldDistributionRegion;
  /**
   * The per-index fill sequence.
   */
  fill: WorldSequence;
};

/**
 * A closed spatial region vocabulary consumed by WorldDistribution.
 */
export type WorldDistributionRegion = WorldDistributionRegionDisc | WorldDistributionRegionPoints | WorldDistributionRegionLattice | WorldDistributionRegionNoise | WorldDistributionRegionHex | null;

/**
 * A planar disc centered on the consumer's origin.
 */
export type WorldDistributionRegionDisc = {
  $type?: "disc";
  /**
   * The disc radius.
   */
  radius: number;
  /**
   * The radial fill count, or null to use the consumer's requested count.
   */
  sampleCount?: number | null;
};

/**
 * A hexagonal disk of instances on the placement's local X/Z plane, one at the centre of every cell within Radius rings of the placement's origin, in HexagonalIndex order: instance i stands where a hex topology of the same radius and cell size centres its cell i (PlanarCentre), so a deal over a board keyed by cell ordinal stands each child on its own cell.
 */
export type WorldDistributionRegionHex = {
  $type?: "hex";
  /**
   * The distance between neighbouring centres, in metres.
   */
  cellSize: number;
  /**
   * The ring count around the centre cell.
   */
  radius: number;
  /**
   * Gets the number of instances the disk holds: DiskCount of its radius.
   */
  count?: number;
};

/**
 * A finite two-axis lattice local to a placement.
 */
export type WorldDistributionRegionLattice = {
  $type?: "lattice";
  /**
   * The first per-copy step.
   */
  stepA: DocumentVector3;
  /**
   * The copy count along StepA.
   */
  countA: number;
  /**
   * The second per-copy step.
   */
  stepB: DocumentVector3;
  /**
   * The copy count along StepB.
   */
  countB: number;
};

/**
 * Deterministic hash-lattice fBm patch admission over a placement-local grid, centered on the placement — one instance at the center of every admitted cell. The placement twin of Noise: same fixed-point fBm, same seed fold against generation.worldSeed, same threshold semantics; here admission stamps a creation copy instead of writing a field value.
 */
export type WorldDistributionRegionNoise = {
  $type?: "noise";
  /**
   * The local grid's cubic cell edge, world units.
   */
  cellSize: number;
  /**
   * Cells along the placement's local +X.
   */
  width: number;
  /**
   * Cells along the placement's local +Z.
   */
  depth: number;
  /**
   * Noise-cell edge in lattice cells (see Frequency). At least 1.
   */
  frequency: number;
  /**
   * The patch admission level in [0, 1); higher = sparser patches.
   */
  threshold: number;
  /**
   * Octave count, 1..4.
   */
  octaves: number;
  /**
   * The hash seed, folded with the world seed.
   */
  seed?: number;
};

/**
 * A cycle of authored spawn poses, each expanded by a planar square.
 */
export type WorldDistributionRegionPoints = {
  $type?: "points";
  /**
   * The spawn-point names.
   */
  names: (string | null)[];
  /**
   * The square half-extent on X and Z.
   */
  halfExtent: number;
};

export type WorldEase = "Linear" | "Smooth" | "Step";

/**
 * Moves, turns or scales a placement an aim names for a body, as the body's own edit (AimPlace): each member authored replaces the placement's own, evaluated when the effect fires, and a position is in the world's space whatever frame the placement is authored in. It refuses when the aim names none.
 */
export type WorldEffectAimMove = {
  $type?: "aimMove";
  /**
   * The aim's id.
   */
  aim: string;
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * Which placement: the aim's current one, or the one it meets.
   */
  target?: WorldAimTarget;
  /**
   * The new x, in metres.
   */
  x?: ExpressionProgramNonNullable2;
  /**
   * The new y, in metres.
   */
  y?: ExpressionProgramNonNullable2;
  /**
   * The new z, in metres.
   */
  z?: ExpressionProgramNonNullable2;
  /**
   * The new yaw, in degrees.
   */
  yawDegrees?: ExpressionProgramNonNullable2;
  /**
   * The new uniform scale; positive.
   */
  scale?: ExpressionProgramNonNullable2;
};

/**
 * Puts down what an aim rests for a body (WorldAim): the creation where it rests, at its yaw and scale, with its template's solidity, under the id aimName(<aim>, <body>, mint) names. The edit is the body's own: it is admitted under the principal that drives the body, as that principal's own edits are, and that principal's world.undo takes it back. The effect refuses when the aim rests nothing.
 */
export type WorldEffectAimPlace = {
  $type?: "aimPlace";
  /**
   * The aim's id.
   */
  aim: string;
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
};

/**
 * Removes a placement an aim names for a body, as the body's own edit (AimPlace); it refuses when the aim names none.
 */
export type WorldEffectAimRemove = {
  $type?: "aimRemove";
  /**
   * The aim's id.
   */
  aim: string;
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * Which placement: the one the aim meets, or the aim's current one.
   */
  target?: WorldAimTarget;
};

/**
 * Applies the same instantaneous world-space rigid impulse body.impulse fires (Δv = impulse / mass, through the server's rigid-body solver — never a second impulse mechanism) to a Key-addressed body, along HeadingKey's own body's forward facing, scaled by a live kind=Fixed state cell's magnitude. The cue gesture's one honest path: billiards charges MagnitudeState by hold duration and fires this on release. Refused by name when the struck body resolves to no active body or carries no 'rigid' kit facet, the heading body resolves to no active body, or the resulting impulse is not representable or exceeds the world's declared rigid speed ceiling.
 */
export type WorldEffectApplyRigidImpulse = {
  $type?: "applyRigidImpulse";
  /**
   * The struck body reference — body:<n>, argmax:<row>/ argmin:<row>, or placement:<id> (see BodyRefVocabulary).
   */
  key: string;
  /**
   * The body reference whose forward facing supplies the impulse direction — the same reference grammar as Key.
   */
  headingKey: string;
  /**
   * The declared kind=Fixed row naming the impulse's magnitude.
   */
  magnitudeState: StateChannelRefNonNullable;
  /**
   * The row's cell key, or null for an unkeyed row.
   */
  magnitudeKey?: StateChannelRefNonNullable;
};

/**
 * Begins a carry: the body Key names picks up the body TargetKey names, by the relationship body.carry begins (WorldPopulation.TryBeginCarry). The carrier's kit authors a carry facet, the target has a collider and stands within the carrier's reach, and neither is already a party to a carry. A rigid target weighs its mass against the carrier's ceiling, and a kinematic one (a walker) its kit's InertialMass. While carried, the target follows the carrier's carry point and takes no step of its own. Refused by name when any of that does not hold, so the firing applies none of its effects.
 */
export type WorldEffectCarryBody = {
  $type?: "carryBody";
  /**
   * The carrier — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * The body picked up, addressed the same way.
   */
  targetKey: StateChannelRefNonNullable;
};

/**
 * Claims a pair joining two live instances of an identity's pools (a link between two notes, a tag on a note) and writes its fields, as ClaimIdentityRecord claims an instance.
 */
export type WorldEffectClaimIdentityPair = {
  $type?: "claimIdentityPair";
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * The pair pool on the identity's own document.
   */
  pool: string;
  /**
   * The left endpoint's slot, an integer expression evaluated when the effect fires.
   */
  left: ExpressionProgramNonNullable2;
  /**
   * The right endpoint's slot, an integer expression evaluated when the effect fires.
   */
  right: ExpressionProgramNonNullable2;
  /**
   * The fields to write, in order.
   */
  fields?: (WorldIdentityRecordValue | null)[] | null;
};

/**
 * Claims the lowest free slot of a record pool on the identity a world-addressed body drives under, and writes its fields after the record's defaults: a note, a mark, an item, a quest's progress. The claim lands with the firing and is rewound with it; once the firing commits, an owned identity saves it and a visitor carries it on its travelling records. The writing world's package must be admitted for the pool (another package's pool and a home-scoped one refuse).
 */
export type WorldEffectClaimIdentityRecord = {
  $type?: "claimIdentityRecord";
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * The pool on the identity's own document.
   */
  pool: string;
  /**
   * The fields to write, in order.
   */
  fields?: (WorldIdentityRecordValue | null)[] | null;
};

/**
 * Consumes the named matched event range only when the enclosing rule commits.
 */
export type WorldEffectConsumeInput = {
  $type?: "consumeInput";
  owner: string;
  pattern: string;
};

/**
 * Designates a subject into a body's named target register, or clears the register. A kit's action designates into its own body the participant that last affected it; a world rule names the body with Key and the subject with TargetKey, or a world point with Placement, Position and the pointX/pointY/pointZ expressions: the same point designation body.designate <register> at:x,y,z makes, which a body program's designated or navigated target walks to.
 */
export type WorldEffectDesignate = {
  $type?: "designate";
  /**
   * The authored target-register name.
   */
  register: string;
  /**
   * Whether the register is filled with a body or a point, or cleared; only a world rule clears or designates a point.
   */
  kind?: WorldBodyDesignationKind;
  /**
   * The body a world rule names — see Key.
   */
  key?: StateChannelRefNonNullable;
  /**
   * The body a world rule designates, required when Kind is Body and refused otherwise. A kit's action names none.
   */
  targetKey?: StateChannelRefNonNullable;
  /**
   * For Point, the placement whose document position is the point's base (its frame composed over its parent, as every consumer reads it), read when the effect fires, so a moved placement is followed; the point is the origin when none is named.
   */
  placement?: string | null;
  /**
   * For Point, the literal point, or its offset from Placement when one is named. Exclusive with the point expressions.
   */
  position?: DocumentVector3;
  /**
   * For Point, a fixed-point expression for the point's x axis, evaluated when the effect fires; PointY and PointZ accompany it, and together they are the point, or its offset from Placement.
   */
  pointX?: ExpressionProgramNonNullable2;
  /**
   * The y axis of the computed point.
   */
  pointY?: ExpressionProgramNonNullable2;
  /**
   * The z axis of the computed point.
   */
  pointZ?: ExpressionProgramNonNullable2;
};

/**
 * Writes one cell of a state row as a body's own edit, as AimPlace puts a placement down: it is admitted under the principal that drives the body, by that principal's grant over the row (an Edit grant a verbs:UpsertStateCell mask narrows to the row's cells), and that principal's world.undo takes it back. A rule's own write (setState) is the world's; this is the write a tool makes for the seat using it, so the world's grants decide which values a visitor may change. The effect refuses when no principal drives the body.
 */
export type WorldEffectEditState = {
  $type?: "editState";
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * The numeric row written.
   */
  state: string;
  /**
   * The value written, in the row's kind, evaluated when the effect fires.
   */
  value: ExpressionProgramNonNullable2;
  /**
   * The cell's key; null for a slot row's one cell.
   */
  cell?: string | null;
};

/**
 * Emits a deterministic presentation-neutral cue (WorldGameplayCue).
 */
export type WorldEffectEmitCue = {
  $type?: "emitCue";
  /**
   * The cue name; see IsValidName.
   */
  name: string;
  /**
   * An optional bounded payload.
   */
  payload?: string | null;
  /**
   * The body the cue is about — a body index, a $cell: indirection, or a bound key.
   */
  key?: StateChannelRefNonNullable;
  /**
   * An optional integer expression, interpreted by the cue's consumer.
   */
  argument?: ExpressionProgramNonNullable2;
};

/**
 * Holds a world-addressed body's producer: it stands down, its body coasting to rest under its motion program, until a rule releases it with ReleaseProducer. A hold is one reason a producer stands down and possession another; the producer starts again, from where the body stands, once neither holds. A rule reads both through producer(each, held|possessed|down).
 */
export type WorldEffectHoldProducer = {
  $type?: "holdProducer";
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
};

/**
 * Paints one lattice field cell, or the cube of Radius around it.
 */
export type WorldEffectPaintField = {
  $type?: "paintField";
  field: string;
  x: number;
  y: number;
  z: number;
  value: number;
  operation?: WorldFieldWriteOp;
  radius?: number;
};

/**
 * A timed planar velocity overlay (the dash): BodyDirection is rotated by the body's attitude at fire time and ridden as authored, never normalized, so it must be unit length, at Speed for DurationSeconds, an exact whole number of engine ticks.
 */
export type WorldEffectPlanarImpulse = {
  $type?: "planarImpulse";
  /**
   * The unit direction in the body's own frame.
   */
  bodyDirection: DocumentVector3;
  /**
   * The overlay's speed, in world units per second at the body's authored size, times the body's live scale.
   */
  speed: number;
  /**
   * How long the overlay rides.
   */
  durationSeconds: number;
  /**
   * The body a world rule names — see Key.
   */
  key?: StateChannelRefNonNullable;
  /**
   * The participant a kit's action addresses — see Target.
   */
  target?: ActionTarget;
  /**
   * Uses the normalized current movement command when nonzero, falling back to the authored body direction.
   */
  useMoveDirection?: boolean;
  /**
   * The body whose attitude turns BodyDirection in place of the pushed body's own, read when the effect fires: a hit's push along its striker's facing whichever way the struck body faces. A world rule's only, addressed as Key is; null (the default) turns the direction by the pushed body's attitude.
   */
  headingKey?: StateChannelRefNonNullable;
};

/**
 * Teleports a world-addressed body to a spawn point or a literal position. The body arrives at rest unless KeepVelocity carries its velocity, in world axes, through the jump.
 */
export type WorldEffectPose = {
  $type?: "pose";
  /**
   * The addressed body.
   */
  key: StateChannelRefNonNullable;
  /**
   * The spawn point the body arrives at, or null for a literal pose.
   */
  spawnPoint?: string | null;
  /**
   * The literal position, in metres, or null for a spawn point.
   */
  position?: DocumentVector3;
  /**
   * The literal pose's yaw, in degrees.
   */
  yawDegrees?: number;
  /**
   * The literal pose's pitch, in degrees.
   */
  pitchDegrees?: number;
  /**
   * The literal pose's roll, in degrees.
   */
  rollDegrees?: number;
  /**
   * Whether the body keeps its velocity through the jump.
   */
  keepVelocity?: boolean;
};

/**
 * Places a body at a live cell of an anchored topology, plus an authored offset, upright or rolled.
 */
export type WorldEffectPoseCell = {
  $type?: "poseCell";
  /**
   * A body reference, including placement:$each.
   */
  key: string;
  /**
   * The declared topology.
   */
  topology: string;
  /**
   * The integer cell ordinal evaluated when the effect fires.
   */
  expression: ExpressionProgramNonNullable2;
  /**
   * The displacement from the cell centre, in world units.
   */
  offset: DocumentVector3;
  /**
   * Whether the body moves there as continuous motion, which a client interpolates and which keeps the body's attitude, velocity and contact state, rather than a teleport that snaps it and drops them. For a rule that moves a body a short step every tick (a lift car); a long jump should teleport.
   */
  glide?: boolean;
  /**
   * The roll a teleport stands the body at, about its forward axis: 180 lays it upside down, as a rule turning a two-faced piece over does. A glide keeps the body's attitude and ignores it.
   */
  rollDegrees?: number;
  /**
   * The pitch a teleport stands the body at, about its right axis: a creation authored standing on its edge (a playing card, whose face looks along its forward axis) is laid flat at 90 or -90. A glide keeps the body's attitude and ignores it.
   */
  pitchDegrees?: number;
  /**
   * The placement whose composed frame the topology's cells and Offset are read in, or null for the world: the cell centre plus the offset is turned by the frame's yaw, scaled by its scale and added to its position, so a topology authored beside a group of rows under one root placement moves and turns with that root. placement:$each names the placement whose id is the swept key, read when the effect fires, so one topology authored in a placement's own frame poses every swept body about the row that placed it (each station's cards about their own station).
   */
  frame?: string | null;
  /**
   * The yaw a teleport turns the body to, in degrees relative to the pose's frame (the named placement's composed yaw, or the anchored topology's yaw when Frame is null), or null to keep the body's own yaw. A glide keeps the body's attitude and ignores it.
   */
  yawDegrees?: number | null;
  /**
   * Whether a teleport carries the body's velocity, in world axes, through the jump; by default a body set down by a teleport arrives at rest, as every arrival does. A glide keeps its velocity anyway.
   */
  keepVelocity?: boolean;
};

/**
 * Releases what a body carries and launches it, in one operation: the target leaves the carry point with the carrier's own velocity plus Launch, turned by the carrier's facing. A rigid target takes the sum as its rigid velocity, held to the world's rigid speed ceiling. A kinematic target takes the launch's rise along its up as its vertical velocity and its planar part as an overlay riding for LaunchSeconds (the overlay planarImpulse rides), or added to its planar velocity when that is zero. The neutral default, no launch, is the plain release body.release makes. Refused by name, with nothing released, when the body carries nothing, the released pose penetrates geometry or another body, or the launched velocity does not fit.
 */
export type WorldEffectReleaseCarried = {
  $type?: "releaseCarried";
  /**
   * The carrier — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * The launch velocity in the carrier's frame (+X right, +Y up, −Z forward), in metres a second; null for none.
   */
  launch?: DocumentVector3;
  /**
   * How long a kinematic target's planar launch rides, at least zero.
   */
  launchSeconds?: number;
};

/**
 * Releases the live instance in one slot of an identity's record pool, and every pair it is an endpoint of; the slot's generation advances, so a reference to the released lifetime reads absent.
 */
export type WorldEffectReleaseIdentityRecord = {
  $type?: "releaseIdentityRecord";
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * The pool on the identity's own document.
   */
  pool: string;
  /**
   * The slot, an integer expression evaluated when the effect fires.
   */
  slot: ExpressionProgramNonNullable2;
  /**
   * The lifetime the release names, or null for whichever is live.
   */
  generation?: ExpressionProgramNonNullable2;
};

/**
 * Releases a world-addressed body's producer from a HoldProducer hold; releasing a body that is not held does nothing.
 */
export type WorldEffectReleaseProducer = {
  $type?: "releaseProducer";
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
};

/**
 * Removes a HUD panel document row by id.
 */
export type WorldEffectRemoveHudPanel = {
  $type?: "removeHudPanel";
  id: string;
};

/**
 * Removes a placement document row by id; inside a transaction it must sit in the closing suffix.
 */
export type WorldEffectRemovePlacement = {
  $type?: "removePlacement";
  id: string;
};

/**
 * Saves the world through the host's save tap.
 */
export type WorldEffectSave = {
  $type?: "save";
};

/**
 * Multiplies a body's vertical velocity (the jump cut; gate on Rising).
 */
export type WorldEffectScaleVerticalVelocity = {
  $type?: "scaleVerticalVelocity";
  /**
   * The multiplier.
   */
  factor: number;
  /**
   * The body a world rule names — see Key.
   */
  key?: StateChannelRefNonNullable;
  /**
   * The participant a kit's action addresses — see Target.
   */
  target?: ActionTarget;
};

/**
 * Writes one state.body register of a world-addressed body: the register a kit's own setState or startTimer writes, in the arena's participant lane, settled through the register's envelope. A counter takes the value. A timer takes it as seconds and counts down from them, rounded up to a whole engine tick, so a rule starts what a presentation then plays at its own rate between ticks; zero or less stops it. The register is the body's, so it crosses to another world with the body and survives a kit recompile; an anonymous seat holds one like any body. Exactly one of Value and Expression is authored. A kit writes its own registers with setState, so this arm refuses in a kit.
 */
export type WorldEffectSetBodyState = {
  $type?: "setBodyState";
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * The state.body register, a counter or a timer.
   */
  state: string;
  /**
   * The literal value.
   */
  value?: number | null;
  /**
   * A bounded fixed-point expression evaluated at fire time.
   */
  expression?: ExpressionProgramNonNullable2;
};

/**
 * Writes one fact on the identity a world-addressed body drives under: the body's cell in the world's reserved WorldIdentityFactLane row and the identity's facts row, together. An owned identity's row is persisted; a visitor's is its travelling row, which its own authority adopts when it comes home. Exactly one of Value and Expression is authored; a body driving under no identity refuses the write rather than minting one.
 */
export type WorldEffectSetIdentityFact = {
  $type?: "setIdentityFact";
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * The fact key on the identity's row.
   */
  fact: string;
  /**
   * The integer literal.
   */
  value?: number | null;
  /**
   * A bounded integer expression evaluated at fire time.
   */
  expression?: ExpressionProgramNonNullable2;
};

/**
 * Writes fields of the live instance in one slot of an identity's record pool, each under the field's own kind and bounds. With a Generation, a slot whose lifetime has moved on refuses rather than writing the instance that replaced it.
 */
export type WorldEffectSetIdentityRecord = {
  $type?: "setIdentityRecord";
  /**
   * The body — an index, a $cell: indirection, or a bound key.
   */
  key: StateChannelRefNonNullable;
  /**
   * The pool on the identity's own document.
   */
  pool: string;
  /**
   * The slot, an integer expression evaluated when the effect fires.
   */
  slot: ExpressionProgramNonNullable2;
  /**
   * The fields to write, in order.
   */
  fields: (WorldIdentityRecordValue | null)[];
  /**
   * The lifetime the write names, or null for whichever is live.
   */
  generation?: ExpressionProgramNonNullable2;
};

/**
 * Writes a body's vertical-velocity channel (the jump launch / the surge).
 */
export type WorldEffectSetVerticalVelocity = {
  $type?: "setVerticalVelocity";
  /**
   * The vertical velocity, in world units per second at the body's authored size; a body whose live scale (bodies.scale) is not one launches at this times its scale, so under the gravity that scales with it the jump rises the same number of its own heights.
   */
  velocity: number;
  /**
   * The body a world rule names — an index, a $cell: indirection, or a bound key. A kit's action names none: it acts on its own body, or on Target.
   */
  key?: StateChannelRefNonNullable;
  /**
   * The participant a kit's action addresses; a world rule refuses any but the default.
   */
  target?: ActionTarget;
};

/**
 * Starts a named timer slot with an authored duration.
 */
export type WorldEffectStartTimer = {
  $type?: "startTimer";
  state: string;
  seconds: number;
  target?: ActionTarget;
};

/**
 * Starts a strike: what the body's action reaches with, a sphere of Radius whose centre moves in the body's own frame from From to To over ActiveSeconds after StartupSeconds, along a timed move's curve, arc and yaw. Each tick the window is open, the authority reports where the sphere first meets another body, and a world rule reads those meetings with forEach: strikes(); what a meeting does is the rule's. A body holds one strike at a time: a new strike replaces the one it holds, and a strike meets each body once. A kit's action's only; the default kit strikes nothing.
 */
export type WorldEffectStrike = {
  $type?: "strike";
  /**
   * The strike's name, which a rule's strike(each, name, <name>) reads.
   */
  name: string;
  /**
   * The sphere's radius, in body-sized world units, positive.
   */
  radius: number;
  /**
   * The centre where the window opens, in the body's frame (+X right, +Y up, −Z forward), in body-sized world units.
   */
  from: DocumentVector3;
  /**
   * The centre where the window closes, before the turn, in the same frame and units.
   */
  to: DocumentVector3;
  /**
   * How long the window stays open, a positive exact whole number of engine ticks.
   */
  activeSeconds: number;
  /**
   * How long after the strike starts its window opens, a non-negative exact whole number of engine ticks.
   */
  startupSeconds?: number;
  /**
   * The offset the centre's path stands off the straight line at its middle, in the body's frame and body-sized units: the path is a parabola that leaves and arrives on the line.
   */
  arc?: DocumentVector3;
  /**
   * The signed turn the centre's path makes about the body's up over the window, in Puck's yaw convention: a swing round the body.
   */
  yawDegrees?: number;
  /**
   * How the centre's progress runs over the window.
   */
  curve?: BodyMotionCurve;
};

/**
 * Moves a body over time, turning it through a signed relative yaw: across its launch plane and along its up in its own frame, or to a point of the world.
 */
export type WorldEffectTimedMove = {
  $type?: "timedMove";
  /**
   * Travel to the right in body-sized world units.
   */
  right: number;
  /**
   * Travel forward in body-sized world units.
   */
  forward: number;
  /**
   * Signed relative turn in degrees, in Puck's yaw convention.
   */
  yawDegrees: number;
  /**
   * Positive duration in exact engine ticks, expressed in seconds.
   */
  durationSeconds: number;
  /**
   * How both travel and yaw are distributed over the duration.
   */
  curve?: BodyMotionCurve;
  /**
   * The recipient of a world rule. A kit action supplies its own body.
   */
  key?: StateChannelRefNonNullable;
  /**
   * Travel along the body's up at the launch, in body-sized world units.
   */
  up?: number;
  /**
   * The height the path stands off the straight line at its middle, along the body's up at the launch, in body-sized world units: the path is a parabola that leaves and arrives on the line.
   */
  arc?: number;
  /**
   * Whether the move owns the body's translation while it runs: its walk and its fall add nothing, it is off its support throughout, and it ends at rest. The default adds the move to ordinary locomotion.
   */
  exclusive?: boolean;
  /**
   * The placement the move ends at, read when the effect fires: the travel is from where the body stands to that placement's position plus TowardOffset, in place of Right, Forward and Up. A world rule's only.
   */
  toward?: string | null;
  /**
   * The offset from Toward's position, in world axes.
   */
  towardOffset?: DocumentVector3;
  /**
   * A swept destination sampled at firing time from the command or the held face.
   */
  contact?: WorldContactTarget | null;
};

/**
 * Upserts a HUD panel document row.
 */
export type WorldEffectUpsertHudPanel = {
  $type?: "upsertHudPanel";
  panel: WorldHudPanel;
};

/**
 * Upserts a placement document row; inside a transaction it must sit in the closing suffix.
 */
export type WorldEffectUpsertPlacement = {
  $type?: "upsertPlacement";
  placement: WorldPlacement;
};

/**
 * An emission facet — a synth voice a world row itself makes (phenomena sound like themselves; a creek is not a speaker). Nullable on WorldPlacement — a facet edit is the row's existing whole-row upsert. Under a repeat facet the emission binds to the placement root only (an 8×8 lattice must not become 64 voices; a per-copy flag is a future facet field, not a schema fork).
 */
export type WorldEmission = {
  /**
   * The referenced Name (must resolve).
   */
  patchId: string;
  /**
   * The emitter level (1 = unity), bounded by MaxLevel.
   */
  level: number;
  /**
   * The audible support radius in world units, or null for the audio defaults' DefaultSpeakerRadius.
   */
  radius?: number | null;
};

export type WorldExports = {
  /**
   * The names a host may read: gates, comparands, expression operands, key indirections, domain and zone references, a board facet's topology and read-back rows.
   */
  reads?: (string | null)[] | null;
  /**
   * The names a host may drive: the rows a kit action, a host rule, or a placement's board facet writes into.
   */
  actions?: (string | null)[] | null;
  /**
   * The names a host's presentation may bind: HUD elements and templates, overlay predicates, camera program scalars, binding wheels and bars.
   */
  bindings?: (string | null)[] | null;
};

/**
 * One of a face's WorldFaceRoutes: where the face leads and what its window shows while the route is chosen.
 */
export type WorldFaceRoute = {
  /**
   * The Name of the destinations row the face's portal and its session source lead to and observe on this route.
   */
  destination: string;
  /**
   * The destination document's border face a mapped arrival lands out of on this route (Counterpart's spelling), or null for the face's own portal's.
   */
  counterpart?: string | null;
  /**
   * The colour the window shows past the deepest nesting on this route, as #RRGGBB, or null for the face's own session's.
   */
  fallback?: string | null;
};

/**
 * The destinations a face leads to and shows, one at a time (Routes): a list of routes and the state cell that chooses among them, so a door is pointed somewhere else by a rule's write rather than by an edit of the document. The face's own Portal and session Source carry everything a route shares (travel, arrival, gate, projection, attention, ripple); a route replaces only where they lead.
 */
export type WorldFaceRoutes = {
  /**
   * The numeric state row whose cell chooses the route (never Text).
   */
  state: string;
  /**
   * The routes, chosen by their 0-based place in this list. At most MaxEntries; each names a different destination. None leaves the face on its fallback for good: an unconnected door.
   */
  entries: (WorldFaceRoute | null)[];
  /**
   * The cell inside State, or null for its slot cell.
   */
  key?: string | null;
  /**
   * The route a cell naming no entry takes, or null for the face itself, a mirror (SelfDestination).
   */
  fallback?: WorldFaceRoute | null;
  /**
   * Whether a cell naming no entry closes the door instead of taking a fallback route. Refused beside Fallback.
   */
  closes?: boolean;
};

export type WorldFacing = {
  /**
   * The fastest the heading turns toward the travel, radians per second; zero (the default) sets no limit.
   */
  rate?: number;
  /**
   * The seconds in which the angle between the heading and the travel halves: each step the heading closes its share of what remains, quickly through a large angle and gently into a small one, and a push that keeps turning (a stick swept round in a circle) is trailed by a bounded angle rather than one that grows. Zero (the default) closes it at once, up to Rate.
   */
  halfLife?: number;
  /**
   * The planar speed, world units per second, below which the heading turns at once whatever Rate and HalfLife say, as a body starting from standing faces its push before its first step. Zero (the default) never does.
   */
  atOnceBelow?: number;
  /**
   * How the body turns round when pushed back against its heading at speed, or null (the default) to turn as the facing does whatever the angle.
   */
  turnAround?: WorldTurnAround | null;
};

export type WorldFarProduct = {
  /**
   * The side, in metres, of the cells the product gathers its vertices into, so its finest level holds about two triangles a cell of surface; its coarser levels, which a far view's draws choose between by the pixels they cover, stay within multiples of it. Within [0.01, 1024]. Absent is one metre.
   */
  cell?: number;
  /**
   * The least size, in metres, a static part's longest side reaches to enter the product: what the nearest far viewer resolves. Within [0, 8192]. Absent keeps every static part.
   */
  minimumSize?: number;
};

/**
 * How the key light's far shadow cascade keeps up with what moves: the casters that moved are drawn again Hertz times a second of presentation time, and the cascade is drawn whole again when the light turns past TurnDegrees, the eye crosses an eighth of its reach or a static caster changes, that redraw spread over at least the frames of one period. A dynamic caster's shadow lags it by up to one period, and every shadow lags a turning light by up to the turn. A device's quality row chooses it (FarShadows).
 */
export type WorldFarShadows = {
  /**
   * The refreshes a second, a whole number from 1 through MaxHertz, where MaxHertz draws moved casters every frame.
   */
  hertz: number;
  /**
   * The light turn, in degrees, a held cascade tolerates, within [0, MaxTurnDegrees]: past it the cascade is drawn again. Zero, the default, takes the engine's: the turn that moves the shadow of a caster as tall as the reach by a quarter of the penumbra the surface pass draws for it and a texel besides.
   */
  turnDegrees?: number;
};

export type WorldFieldCondition = {
  /**
   * The field read at the cell.
   */
  field: string;
  /**
   * The comparison.
   */
  comparison: ExpressionComparisonNonNullable;
  /**
   * The scalar compared against (literal or state-row reference).
   */
  value: WorldLatticeScalar | null;
};

export type WorldFieldTopology = {
  $type?: "field";
  /**
   * Cells along +X.
   */
  width: number;
  /**
   * Cells along +Z.
   */
  depth: number;
  /**
   * Cells along +Y -- 1 is a ground lattice.
   */
  layers?: number;
  /**
   * Simulation ticks between reaction steps.
   */
  stepEveryTicks?: number;
  /**
   * The per-step reactions, applied in document order.
   */
  reactions?: (WorldReaction | null)[] | null;
  /**
   * A nonnegative scalar body motion reads within the bounded region. Zero leaves motion unchanged.
   */
  travelResistance?: WorldLatticeScalar | null;
  /**
   * The topology's name — what a row's cellsOf domain references.
   */
  name: string;
  /**
   * The minimum corner, world units.
   */
  origin: DocumentVector3;
  /**
   * The cubic cell edge, world units.
   */
  cellSize: number;
};

export type WorldFieldWrite = {
  /**
   * The field written at the cell.
   */
  field: string;
  /**
   * Set or add.
   */
  op: WorldFieldWriteOp;
  /**
   * The constant written or added; the result clamps to the field's range.
   */
  value: WorldLatticeScalar | null;
  /**
   * For Add, a distinct donor field at the same cell. Transfers at most Value, donor availability above its minimum, and destination capacity; debits exactly what is deposited.
   */
  takeFrom?: string | null;
  /**
   * Optional amount to leave in the donor, or its declared minimum when greater. Requires TakeFrom.
   */
  retain?: WorldLatticeScalar | null;
};

/**
 * How a transform writes a field cell.
 */
export type WorldFieldWriteOp = "Set" | "Add";

export type WorldFlockProfile = {
  /**
   * Inclusive sensing radius, in world units.
   */
  range: number;
  /**
   * Personal-space radius, no greater than Range.
   */
  separationRadius: number;
  /**
   * Maximum inspected candidates, including rejected ones, per sensing update. A sensed target and local neighbors share this one sample, using the larger of their ranges.
   */
  candidateBudget: number;
  /**
   * Maximum nearest sampled neighbors retained, no greater than CandidateBudget.
   */
  maxNeighbors: number;
  /**
   * Neighbor and sensed-target refresh interval; zero means every simulation step. Sensed targets hold their last observed position between samples. Designations, route goals, and heading blend every step.
   */
  updateSeconds: number;
  /**
   * Tangent-plane or three-dimensional motion.
   */
  space: WorldFlockSpace;
  /**
   * Local repulsion weight in [0,1].
   */
  separation: number;
  /**
   * Neighbor mean-heading weight in [0,1].
   */
  alignment: number;
  /**
   * Neighbor centroid-attraction weight in [0,1].
   */
  cohesion: number;
  /**
   * Selected target or route waypoint weight in [0,1].
   */
  goal: number;
  /**
   * Current heading persistence weight in [0,1].
   */
  inertia: number;
  /**
   * Distance inside which the goal term becomes zero.
   */
  arrivalDistance: number;
  /**
   * Forward sensing half-angle in (0,180]. Coincident neighbors remain perceptible.
   */
  halfAngleDegrees: number;
  /**
   * Whether every sampled neighbor must pass a deterministic solid-field sight test.
   */
  requiresLineOfSight: boolean;
  /**
   * Optional volume/medium navigation domain constraining the body's integrated locomotion while this producer runs. Its agentRadius must enclose the kit's collider about the body root. Invalid steps stop, without teleporting or finding an escape route. Later external impulses, contacts, and authority teleports remain separate.
   */
  movementDomain?: string | null;
  /**
   * Optional Fixed expression weighting each retained neighbor in the centroid. Left is the observer, right the neighbor. State-backed facts only; sampled at UpdateSeconds, clamped to [0,1], arithmetic failure reads zero, absent reads one. This does not filter separation or increase the candidate budget.
   */
  cohesionAffinity?: ExpressionProgramNonNullable2;
  /**
   * Independent Fixed expression weighting each retained neighbor's heading, under the same contract as CohesionAffinity. Affinities select relative influence; the outer Alignment and Cohesion weights set term strength.
   */
  alignmentAffinity?: ExpressionProgramNonNullable2;
};

export type WorldFlockSpace = "Tangent" | "Volume";

/**
 * One side of a form transition: a band that sweeps over the form's real surface, building it behind the band as it arrives or dissolving it as it leaves, with an emissive edge and motes that settle onto or rise off the surface the band crosses; and, for a form shed or assembled piece by piece, each moving part of it launched off with a seeded impulse (bouncing off the world's real surfaces) or flown in from a scattered start to lock into place. Every value has a neutral default, so an author states only what the effect needs; the standard package's form transition module (worlds/standard/form-transition.puck) chooses the values its effects use.
 */
export type WorldFormEffect = {
  /**
   * How long the band takes to sweep the form, seconds; positive.
   */
  seconds?: number;
  /**
   * How long after the switch the effect starts, seconds; not negative. A leaving form waits drawn whole, an arriving one waits undrawn.
   */
  delay?: number;
  /**
   * The way the band sweeps, in the creation's own frame, or null for up.
   */
  direction?: DocumentVector3;
  /**
   * The edge's hex colour (#RRGGBB), or null for white.
   */
  edgeColor?: string | null;
  /**
   * The edge's luminance, nits; zero draws no edge.
   */
  edgeLuminance?: number;
  /**
   * How far behind the band the edge glows, metres.
   */
  edgeWidth?: number;
  /**
   * How far the band's front wanders along its sweep by the lattice noise at each surface point, metres; zero is a flat front.
   */
  roughness?: number;
  /**
   * The wavelength of that noise, metres; positive.
   */
  roughnessScale?: number;
  /**
   * How many motes rise off or settle onto the form; zero for none.
   */
  motes?: number;
  /**
   * The motes' hex colour, or null for the edge's.
   */
  moteColor?: string | null;
  /**
   * The motes' luminance at their brightest, nits.
   */
  moteLuminance?: number;
  /**
   * A mote's diameter, metres.
   */
  moteSize?: number;
  /**
   * A mote's life, seconds.
   */
  moteSeconds?: number;
  /**
   * How fast a mote drifts off the surface, metres a second.
   */
  moteSpeed?: number;
  /**
   * The acceleration a mote takes along world up, metres a second squared; negative falls.
   */
  moteRise?: number;
  /**
   * How fast a mote's drift turns about the sweep, radians a second.
   */
  moteSwirl?: number;
  /**
   * Whether the form's moving parts fly apart (leaving) or fly together (arriving) as separate pieces, each with a band of its own, rather than the whole form under one band.
   */
  pieces?: boolean;
  /**
   * How fast a shed piece is launched off the body, metres a second; an assembling piece's flight is timed to PieceSeconds instead.
   */
  pieceSpeed?: number;
  /**
   * How much of a shed piece's launch leans up, from zero (straight out from the body) to one.
   */
  pieceLift?: number;
  /**
   * How fast a piece tumbles, radians a second.
   */
  pieceSpin?: number;
  /**
   * The acceleration a shed piece falls by, metres a second squared.
   */
  pieceGravity?: number;
  /**
   * The share of its speed a shed piece keeps off a surface it strikes, from zero to one.
   */
  pieceBounce?: number;
  /**
   * How far from its place an assembling piece starts, metres.
   */
  pieceReach?: number;
  /**
   * How long a piece flies before its band sweeps it (shed) or how long an assembling piece takes to reach its place, seconds.
   */
  pieceSeconds?: number;
  /**
   * The most a piece's start is delayed past the effect's, seconds, drawn per piece.
   */
  pieceStagger?: number;
  /**
   * How long after one layer of pieces starts the next does, seconds: a shed launches a creation's outermost layer first, an assembly lands its innermost first. Zero starts every layer together.
   */
  pieceLayerSeconds?: number;
  /**
   * Gets the longest any part of the effect plays from the switch, seconds: its delay, its staggered pieces' flights and its sweep, and the last motes' lives after it; a form is let go once this has passed.
   */
  totalSeconds?: number;
};

export type WorldFormSwitch = {
  /**
   * The other look's name, as its row spells it.
   */
  look: string;
  /**
   * What plays as this look starts to be worn after Look, or null for the transition's own.
   */
  arrive?: WorldFormEffect | null;
  /**
   * What plays as this look stops being worn for Look, or null for the transition's own.
   */
  leave?: WorldFormEffect | null;
};

export type WorldFormTransition = {
  /**
   * What plays as the look starts to be worn, or null for an instant start.
   */
  arrive?: WorldFormEffect | null;
  /**
   * What plays as the look stops being worn, or null for an instant end. While it plays, the outgoing form is drawn beside the incoming one.
   */
  leave?: WorldFormEffect | null;
  /**
   * The effects that replace Arrive and Leave for a switch with one particular look (a suit shed piece by piece when the next form is another suit, dissolved when it is the bare body), or null for none.
   */
  switches?: (WorldFormSwitch | null)[] | null;
  /**
   * What plays as a piece comes off by its lane while the look is worn (a creation shape's piece with a lane), outside any form change: played in pieces on that piece and what hangs from it. null takes the piece off at once.
   */
  detach?: WorldFormEffect | null;
  /**
   * What plays as such a piece goes back on, played in pieces the same way; null puts it back at once.
   */
  attach?: WorldFormEffect | null;
};

export type WorldFrameBar = {
  /**
   * The window's client width in pixels.
   */
  width: number;
  /**
   * The window's client height in pixels.
   */
  height: number;
  /**
   * The presented frames a second the device must hold at that size.
   */
  hertz: number;
};

/**
 * The WorldScreenSource arms that produce a sampled frame — Producer, View and Probe — carrying its own JsonPolymorphicAttribute over the same three discriminators (producer/view/probe) their parent union uses, so a member declared as this narrower type round-trips the identical JSON a full WorldScreenSource screen row does. A WorldProbe socket is the driving consumer: it plugs one of these into each named input rather than the wider union, which would legally admit a decal, machine, text or none source no probe kernel can sample.
 */
export type WorldFrameSource = WorldScreenSourceProducer | WorldScreenSourceView | WorldScreenSourceProbe | null;

/**
 * The WorldScreenSource arms that produce a sampled frame — Producer, View and Probe — carrying its own JsonPolymorphicAttribute over the same three discriminators (producer/view/probe) their parent union uses, so a member declared as this narrower type round-trips the identical JSON a full WorldScreenSource screen row does. A WorldProbe socket is the driving consumer: it plugs one of these into each named input rather than the wider union, which would legally admit a decal, machine, text or none source no probe kernel can sample.
 */
export type WorldFrameSourceNonNullable = WorldScreenSourceProducer | WorldScreenSourceView | WorldScreenSourceProbe | null;

export type WorldGenerationDefaults = {
  /**
   * Folded into every site's Pcg32XshRr starting state. Defaults to 0.
   */
  worldSeed?: number;
};

export type WorldGrant = {
  /**
   * What holds the grant — an actor, a group, or another document.
   */
  grantee?: Grantee;
  /**
   * The capability conferred.
   */
  capability?: WorldCapability;
  /**
   * The subject the capability scopes to.
   */
  subject?: GrantSubject;
  /**
   * Whether the grant is held exclusively (single holder per capability+subject).
   */
  exclusive?: boolean;
  /**
   * The per-tick dispatch allowance for the row's capability — compute, not space (a request costs a host dispatch, not a record in a region). Only an Observe or Drive grant to an untrusted principal (Addon/ Peer) may carry one today: the grant door (Server.WorldGrants.TryGrant) requires it there (a defaulted budget would silently decide a DoS ceiling), refuses 0 (accepted-and-inert — grant nothing instead), and refuses it everywhere else (a trusted principal's grant, or Present/Control/ Mutate/Edit) — those doors do not meter yet, and a field admitted ahead of enforcement would be a lie in the schema. The effective ceiling at the addon door is min(Budget, Puck.Scripting.AddonAbi.MaxOutCells) — deliberately not enforced here at the grant door, so the grant schema and the ABI capacity constant stay free to move independently.
   */
  budget?: number | null;
  /**
   * An untrusted contributor's channel reach on a Drive row, carried alone: which declared ordinals this contributor may touch at all. Reach is not consent; a reached channel contributes nothing until the occupying seat authors a positive ceiling for it.
   */
  reach?: WorldChannelSelection | null;
  /**
   * The logical names selected by the occupying seat's ceiling gesture on its own Drive row. The seat may issue the gesture repeatedly to give different channels different ceilings; each gesture writes only the names it selects and leaves the rest unchanged, while revocation clears the whole ceiling value.
   */
  consent?: WorldChannelSelection | null;
  /**
   * The pool ceiling c (raw Q16.16, 0 < c ≤ One) bounding how far the untrusted pool may pull the channels Consent names away from the human's own value. It is one number per (seat, channel), authored by the seat, and the grant door enforces exactly that: a row carrying a ceiling must be the occupying seat's own row (seatN drive body:N) and must name the channels it applies to. It is never carried on a contributor's row and never derived across rows — no combination of contributor-declared numbers (max, sum, or min) is defensible, and a contract nobody can state as a single number is not one. 0 is refused at the door, mirroring Budget's 0 refusal verbatim: pool-but-never-reach is accepted-and-inert, so grant nothing instead of a ceiling that can never fire. A ceiling authored in the world document is withheld at boot (the row itself still applies) — see Server.WorldServer's constructor: the document may pre-wire a contributor's reach, but consent is a thing only a seated human grants live.
   */
  ceiling?: number | null;
  /**
   * The MutationKindMask a row admits — legal only on a Mutate row over a concrete Section, Creation, or Placement subject, or an Edit row over a concrete State subject (never the wildcard — "which kinds" presupposes one bounded target — and never any other capability). The grant door refuses a bit outside the target's own declared kind set (WorldMutationKindCatalog.KindsOf(section), where a row-scoped subject resolves to the section that owns it, or KindsOf(WorldSection.State) for an Edit row) and refuses an effective mask of zero (an admitted-but-inert bit set is a grant that lies — the identical "grant nothing instead" rule Budget's 0 and Ceiling's 0 already enforce). On an Edit row this is what separates bumping a state row from redefining it: verbs:UpsertStateCell,RemoveStateCell admits the per-cell writes while denying the whole-row UpsertStateRow/RemoveStateRow that could re-author the row's envelope. An unmasked Edit row keeps full reach over its subject, so deny-by-default plus opt-in narrowing holds and no seeded row changes meaning. A null mask on a re-grant of the same (Grantee, Capability, Subject) row clears a previously-recorded mask — unlike Budget/Reach, which only ever write when the incoming grant carries one and otherwise leave the prior value untouched; a mask a re-grant does not repeat is a mask the operator meant to take back, not one this door defaults into surviving silently. Revoking the row clears it outright. When a principal holds both a concrete row and the (trusted-only) wildcard row, the deciding row from Rule governs which mask applies — ConcreteHold beats WildcardHold, exactly as it does for the bare allow/deny check.
   */
  kindMask?: MutationKindMask;
  /**
   * The per-tick event-cell allowance for an Observe row over an event-bearing subject (Body, Screen, Region, Seat, or Adjacency) — a grant-row property alongside Budget, metering a different cost: Budget meters query dispatch (a guest asking), this meters event push volume (the host telling) — two separate meters, never one renamed. A row with no EventBudget still observes normally (a bare observe body:<n> keeps working exactly as before) but receives no events for that subject. Required (refused by name otherwise) on an Observe row over Region, Seat, Screen, or Adjacency, since those subject kinds carry no other live meaning — an event-bearing subject with no event budget would be accepted-and-inert, the identical rule Budget's own 0-refusal enforces. That requirement stacks with (never replaces) the pre-existing rule that every untrusted principal's Observe row also needs Budget: the dispatch meter does not know a subject carries no query verb, so an observe region:<name> row needs both Budget and EventBudget today. Refused on any capability but Observe, and eventBudget:0 is refused unconditionally (grant nothing instead).
   */
  eventBudget?: number | null;
  /**
   * The timed-channel-press ceiling in raw Q16.16 seconds. Legal only on a Drive row and bounded by the server's engine backstop. Omission selects DefaultHoldSeconds; zero forbids timed holds while leaving live held input untouched.
   */
  holdCeiling?: number | null;
  /**
   * The DocumentWriteMask a row admits on the cross-document durable-state write-back channel — legal only on a Mutate row over a concrete State subject, the one door that speaks WorldDocumentWriteKind operations (see Server.WorldOwnedWorlds.Decide). A separate field from KindMask, not a second reading of it: the two vocabularies share a bit-lane shape and nothing else, and collapsing them into one ulong made bit 0 mean UpsertKit on one row and Set on another. Same zero/inadmissible-bit refusals and same clear-on-re-grant rule as KindMask.
   */
  writeMask?: DocumentWriteMask;
};

export type WorldGravity = {
  /**
   * The evaluation strategy.
   */
  solver: WorldGravitySolver;
  /**
   * The non-negative proportionality constant applied to every source mass.
   */
  gravitationalConstant: number;
  /**
   * The positive Plummer softening length that bounds the force at short range.
   */
  softeningLength: number;
  /**
   * The static sources, or empty for a field summed from bodies alone.
   */
  attractors: (WorldGravityAttractor | null)[];
  /**
   * A constant acceleration added to every solved answer, in world units per second squared. Point masses cannot express a uniform field, so this is how a world keeps a flat floor underfoot while its attractors own the space around them: authored as an acceleration, it is already what a body integrates.
   */
  uniform?: DocumentVector3;
  /**
   * Ergonomic point/planet presets lowered to static masses through the same Plummer kernel as Attractors. Absent means none.
   */
  points?: (WorldGravityPoint | null)[] | null;
  /**
   * Bounded placement-relative influences evaluated after the global solve. Absent means none.
   */
  areas?: (WorldGravityArea | null)[] | null;
  /**
   * Closed-form orbits, each about a placement. Absent means none.
   */
  orbits?: (WorldGravityOrbit | null)[] | null;
  /**
   * Far sources whose pull reaches the world as a tide. Absent means none.
   */
  tides?: (WorldGravityTide | null)[] | null;
  /**
   * The placement the tide is formed at: the point of the world that falls freely with the far sources' pull. Absent is the world's origin.
   */
  tideOrigin?: string | null;
  /**
   * How a hierarchical Solver builds and opens its tree (WorldGravityTree); read only by FastMonopole and AdaptiveFmm. Absent takes Exact.
   */
  tree?: WorldGravityTree | null;
  /**
   * Gets a value indicating whether the section declares an active global or bounded local field, an orbit or a tide.
   */
  isActive?: boolean;
};

export type WorldGravityArea = {
  /**
   * The placement whose position, yaw, scale, and optional body attachment the area follows.
   */
  placementId: string;
  /**
   * The deterministic composition priority. Lower values apply first; authored order breaks ties, so a later equal-priority row applies later.
   */
  priority: number;
  /**
   * Whether the matching area's acceleration combines with or replaces the accumulated answer.
   */
  mode: WorldGravityAreaMode;
  /**
   * The placement-relative analytic bound. Boundary points are included.
   */
  bounds: WorldGravityAreaBounds;
  /**
   * The placement-relative acceleration form.
   */
  acceleration: WorldGravityAreaAcceleration;
  /**
   * The depth inside the bound, in world units, over which the area's weight rises smoothly from nothing at the bound to one. Zero, the default, gives the area its whole weight everywhere inside. At a weight between the two a Replace area mixes its answer with the accumulated one in that proportion and a Combine area adds that share of its own, so a body passing between two areas turns across the depth and never in one tick.
   */
  blend?: number;
  /**
   * A Fixed state row whose value, clamped to zero through one, multiplies the area's weight: zero takes the area out of the fold altogether. Absent is one.
   */
  weight?: string | null;
  /**
   * A Fixed state row whose signed value multiplies the area's acceleration: minus one turns the pull about. Absent is one.
   */
  scale?: string | null;
  /**
   * Three Fixed state rows that supply a Directional area's placement-local vector in place of the authored one. Each is a row of its own so each may be a followed row: another world's value, read here as gravity.
   */
  vector?: WorldGravityAreaVector | null;
};

export type WorldGravityAreaAcceleration = WorldGravityAreaAccelerationDirectional | WorldGravityAreaAccelerationRadial | WorldGravityAreaAccelerationAxial | WorldGravityAreaAccelerationPlanar | WorldGravityAreaAccelerationPointMass | WorldGravityAreaAccelerationSurface | null;

export type WorldGravityAreaAccelerationAxial = {
  $type?: "axial";
  /**
   * The nonzero signed acceleration magnitude in world units per second squared.
   */
  magnitude: number;
  /**
   * The line's placement-local direction, rotated by the placement's resolved yaw. Absent is the placement's own Y axis.
   */
  axis?: DocumentVector3;
};

export type WorldGravityAreaAccelerationDirectional = {
  $type?: "directional";
  /**
   * The acceleration vector in world units per second squared. Zero is admitted so Replace can author a zero-gravity pocket. An area's Vector rows, where authored, supply the vector in its place.
   */
  value: DocumentVector3;
};

export type WorldGravityAreaAccelerationPlanar = {
  $type?: "planar";
  /**
   * The nonzero signed acceleration magnitude in world units per second squared.
   */
  magnitude: number;
  /**
   * The plane's placement-local normal, rotated by the placement's resolved yaw. Absent is the placement's own Y axis.
   */
  normal?: DocumentVector3;
};

export type WorldGravityAreaAccelerationPointMass = {
  $type?: "point";
  /**
   * The nonzero signed acceleration at the reference radius.
   */
  surfaceGravity: number;
  /**
   * The positive distance from the origin at which the surface value holds, multiplied by the placement's scale.
   */
  referenceRadius: number;
};

export type WorldGravityAreaAccelerationRadial = {
  $type?: "radial";
  /**
   * The nonzero signed acceleration magnitude in world units per second squared.
   */
  magnitude: number;
};

export type WorldGravityAreaAccelerationSurface = {
  $type?: "surface";
  /**
   * The nonzero signed acceleration magnitude in world units per second squared.
   */
  magnitude: number;
};

export type WorldGravityAreaBounds = WorldGravityAreaBoundsSphereBounds | WorldGravityAreaBoundsBoxBounds | null;

export type WorldGravityAreaBoundsBoxBounds = {
  $type?: "box";
  /**
   * The positive placement-local half extents, multiplied by the placement's scale.
   */
  halfExtents: DocumentVector3;
};

export type WorldGravityAreaBoundsSphereBounds = {
  $type?: "sphere";
  /**
   * The positive placement-local radius, multiplied by the placement's scale.
   */
  radius: number;
};

export type WorldGravityAreaMode = "Combine" | "Replace";

export type WorldGravityAreaVector = {
  /**
   * The Fixed slot row holding the vector's placement-local x.
   */
  x: string;
  /**
   * The Fixed slot row holding the vector's placement-local y.
   */
  y: string;
  /**
   * The Fixed slot row holding the vector's placement-local z.
   */
  z: string;
};

export type WorldGravityAttractor = {
  /**
   * The placements row whose position the source sits at. The row need not be solid or visible; only its transform is read.
   */
  placementId: string;
  /**
   * The source's non-negative gravitational mass.
   */
  mass: number;
};

export type WorldGravityOrbit = {
  /**
   * The orbit's name, unique in the section.
   */
  name: string;
  /**
   * The placement at the orbit's focus. One attached to a body follows that body, so an orbit nests about a body riding another.
   */
  around: string;
  /**
   * The positive semi-major axis, in world units.
   */
  semiMajorAxis: number;
  /**
   * The positive period, an exact whole number of engine ticks.
   */
  periodSeconds: number;
  /**
   * The eccentricity, zero for a circle and below MaxEccentricity.
   */
  eccentricity?: number;
  /**
   * The tilt of the orbit's plane from the world's XZ plane, about its line of nodes.
   */
  inclinationDegrees?: number;
  /**
   * The heading of the line of nodes about +Y from +X.
   */
  ascendingNodeDegrees?: number;
  /**
   * The angle in the plane from the line of nodes to the periapsis.
   */
  periapsisDegrees?: number;
  /**
   * The fraction of a turn past the periapsis at engine tick zero.
   */
  phase?: number;
  /**
   * The population body that rides the orbit, or absent for an orbit nothing rides.
   */
  bodyIndex?: number | null;
  /**
   * A state row whose nonzero value keeps the body on the orbit. Absent rides always.
   */
  riding?: string | null;
  /**
   * The speed, in world units per second, at which a body away from the orbit closes on it once it rides again, on top of the orbit's own motion: it catches the rails rather than jumping onto them. Zero, the default, puts the body on the orbit at once.
   */
  joinSpeed?: number;
  /**
   * A Fixed state row whose value's fractional part is the orbit's phase, in place of the engine tick: one whole unit of the row is one turn, and Phase is added to it. The row is the orbit's clock, so a row another world owns and this one follows places the orbit where that world's clock says, and writing or holding the row moves or holds the body. PeriodSeconds then states the period the row's own advance gives and places nothing. Absent reads the engine tick.
   */
  phaseBy?: string | null;
};

export type WorldGravityPoint = {
  /**
   * The placements row at the point source's centre.
   */
  placementId: string;
  /**
   * The positive acceleration magnitude, in world units per second squared, promised at ReferenceRadius after the world's authored softening is applied.
   */
  surfaceGravity: number;
  /**
   * The positive distance from the source centre at which SurfaceGravity is promised. For a planet this is its surface radius; a source need not carry geometry.
   */
  referenceRadius: number;
};

export type WorldGravitySolver = "Pairwise" | "FastMonopole" | "AdaptiveFmm";

export type WorldGravityTide = {
  /**
   * The positive acceleration the source would give at ReferenceRadius from its centre, in world units per second squared. With the radius it states the source's mass in the quantities a designer observes.
   */
  surfaceGravity: number;
  /**
   * The positive distance from the source's centre at which SurfaceGravity holds.
   */
  referenceRadius: number;
  /**
   * The placement at the source's centre, in this world's frame. Exactly one of this and Orbit is authored.
   */
  placementId?: string | null;
  /**
   * The orbit whose position is the source's centre.
   */
  orbit?: string | null;
  /**
   * A Fixed state row whose value multiplies the source's mass: a followed row carries another world's mass here, and zero is a source that has gone. Absent is one.
   */
  scale?: string | null;
};

export type WorldGravityTree = {
  /**
   * The opening angle in [0, 1]: the size a distant cell may subtend before it is opened rather than summed whole. Larger is faster and less exact; 0 (the default) opens every cell, so the solve is the exact pairwise answer.
   */
  openingAngle?: number;
  /**
   * The most sources a leaf holds before it splits, at least 1. It shapes the tree, and so the answer, only under a non-zero opening angle.
   */
  leafCapacity?: number;
  /**
   * The tree's depth limit, 1..64. Like LeafCapacity, it changes the answer only under a non-zero opening angle.
   */
  maximumDepth?: number;
};

export type WorldGroup = {
  /**
   * The group's stable id, unique within Groups — the token Group carries as a grant principal. SafeName-typed (the For precedent: a scoped session's process-local instance name is composed from this id, spelled by ToFile, in WorldSessionResolver.MintInstanceName; a document refuses an id carrying ~, which keeps that spelling injective).
   */
  id: SafeName;
  /**
   * The owning kind's name — validated to reference a declared WorldGroupKind (unknown-by-name).
   */
  kindName: string;
  /**
   * The current flat membership rows. Each row is a local actor or verified external identity, with role, stable join ordinal, and optional tags. Group refs are refused; the roster is bounded by the kind's own Capacity.
   */
  members: (WorldGroupMember | null)[];
  /**
   * The row's own tags — what a Tagged destination selector matches against: a traveler resolving a tagged destination is expected to hold exactly one membership among rows carrying the selector's tag, never zero or several. Validated non-empty and distinct when present; null/absent means this row carries none, which is not the same as an authored empty list (refused — omit the member instead).
   */
  tags?: (string | null)[] | null;
  /**
   * The monotonic revision, incremented by each accepted membership mutation.
   */
  revision?: number;
  /**
   * The next never-reused join ordinal; it remains advanced after a member leaves and is not derived from Revision.
   */
  nextJoinOrdinal?: number;
};

export type WorldGroupEvictionPolicy = "Remove" | "Disband";

export type WorldGroupKind = {
  /**
   * The kind's stable name, unique within Kinds — the vocabulary a KindName reference is validated against (unknown-by-name, the same shape as the state-row cell-existence refusal).
   */
  name: string;
  /**
   * The role→capability map (see WorldGroupRole). May be empty — a kind with no roles reaches no capability at all through its group grantee, so any grant naming it is refused as unreachable.
   */
  roles: (WorldGroupRole | null)[];
  /**
   * The lifetime/persistence policy (see WorldGroupLifetime) — runtime groups only.
   */
  lifetime: WorldGroupLifetime;
  /**
   * What a kick does to the kicked member's row — and, under Disband, to the whole group (see WorldGroupEvictionPolicy).
   */
  evictionPolicy: WorldGroupEvictionPolicy;
  /**
   * The maximum concurrent members a group of this kind admits — one minor authored field within MaxMembersPerGroup, the population ceiling this substrate is bounded against.
   */
  capacity: number;
};

export type WorldGroupLifetime = "Ephemeral" | "Persistent";

export type WorldGroupMember = {
  /**
   * The local or verified member identity.
   */
  ref: WorldMemberRef;
  /**
   * The declared role name, or null for no role-scoped capability; validators must not infer a role.
   */
  role: string | null;
  /**
   * The monotonic succession ordinal assigned when this member joined the group.
   */
  joinOrdinal: number;
  /**
   * Optional non-empty tags attached to this member.
   */
  tags?: (string | null)[] | null;
};

export type WorldGroupRole = {
  /**
   * The role's stable name, unique within its kind.
   */
  name: string;
  /**
   * The capabilities a member acting under this role may be granted through the group principal. Never empty — a role reaching nothing is a role that could not exist without lying about what it is for.
   */
  capabilities: WorldCapability[];
};

export type WorldGroupSelector = WorldGroupSelectorNamed | WorldGroupSelectorTagged | null;

export type WorldGroupSelectorNamed = {
  $type?: "named";
  /**
   * The Id this destination is bound to. Must resolve to a declared group row — an undeclared id refuses by name.
   */
  group: string;
};

export type WorldGroupSelectorTagged = {
  $type?: "tagged";
  /**
   * The tag every candidate membership is matched against. Must be non-empty.
   */
  tag: string;
};

export type WorldGroupsSection = {
  /**
   * The declared kind catalog.
   */
  kinds: (WorldGroupKind | null)[];
  /**
   * The group roster — authored and runtime rows in one list (see WorldGroup).
   */
  groups: (WorldGroup | null)[];
  /**
   * The ownership bindings (see WorldOwnership). May be empty.
   */
  ownership: (WorldOwnership | null)[];
};

export type WorldHapticMode = "Level" | "Rise" | "Change";

export type WorldHapticRow = {
  /**
   * The row's stable id, unique within haptics.
   */
  id: string;
  /**
   * The low-frequency motor intensity, in [0, 1].
   */
  low: BindableScalar;
  /**
   * The high-frequency motor intensity, in [0, 1].
   */
  high: BindableScalar;
  /**
   * The finite pulse duration, in seconds ((0, MaxDurationSeconds]).
   */
  durationSeconds: number;
  /**
   * The state-driven trigger scalar for Rise and Change modes; omitted in Level mode.
   */
  signal?: BindableScalar;
  /**
   * How the row fires (WorldHapticMode).
   */
  mode?: WorldHapticMode;
  /**
   * Optional target seat (seat1..seat4), or null for every local joined seat.
   */
  seat?: string | null;
};

export type WorldHighlightRow = {
  /**
   * The row's stable id, unique within the section, and the name its files carry.
   */
  id: string;
  /**
   * The state-driven trigger.
   */
  signal: BindableScalar;
  /**
   * How many presented frames one trigger writes, from 1 to MaxFrames.
   */
  frames?: number;
  /**
   * The seconds between the trigger and the first written frame, so a still shows what the trigger led to, from 0 to MaxDelaySeconds.
   */
  delaySeconds?: number;
};

export type WorldHold = {
  /**
   * The row's name, unique within the list — the body.hold read-back token.
   */
  name: string;
  /**
   * Whether this row needs a surface (Surface) or holds the body where it is (Free).
   */
  bond: BodyHoldBond;
  /**
   * What holds the body once the row is taken.
   */
  hold: BodyHoldKind;
  /**
   * The inclusive angle band, in degrees, between an admitted surface normal and gravity-up: [0, 60] is floors, [60, 120] walls, [0, 180] everything. Required for Surface, refused for Free.
   */
  cone?: DocumentVector2;
  /**
   * The inward pull, world units per second, under Pull. Applied as a positional standoff, so it closes a gap the surface opens without ever pushing the body through it.
   */
  pull?: number;
  /**
   * The fraction of gravity cancelled under Lift: 1 hovers, 0.5 halves the fall.
   */
  lift?: number;
  /**
   * The travel speed along the hold's tangent plane, world units per second, or null to ride the kit's own resolved move speed.
   */
  speed?: number | null;
  /**
   * How far a surface row's probes search, world units. Required positive for Surface.
   */
  reach?: number;
  /**
   * How far the body's up axis blends from gravity-up toward the surface normal, in [0, 1].
   */
  upLean?: number;
  /**
   * Where the hold's frame takes its forward direction when the surface leaves it free.
   */
  forward?: BodyHoldForward;
  /**
   * Whether driving into an admitted face takes this row with no channel press.
   */
  onDrive?: boolean;
  /**
   * The least alignment, in [0, 1], between the commanded direction and the face's inward normal before OnDrive takes it. Inert without it.
   */
  driveAlignment?: number;
  /**
   * The declared channel name whose held read drops this row, or null for a row no channel can drop.
   */
  release?: string | null;
  /**
   * What the row spends while held, or null for a row that spends nothing.
   */
  spend?: WorldHoldSpend | null;
  /**
   * The medium's own displacement law. Required for Medium and refused on every other bond.
   */
  medium?: WorldHoldMedium | null;
  /**
   * The vertical arc this row falls under. Required for Gravity and Lift; refused for Pull, None, and every Medium row.
   */
  gravity?: WorldHoldGravity | null;
  /**
   * The vertical-channel envelope Gravity's terminal fall speed and Medium's terminal rise/sink speeds share. Required for a Medium bond and for a Gravity/Lift hold short of full lift; refused otherwise.
   */
  envelope?: WorldHoldEnvelope | null;
  /**
   * The fraction of the kit's resolved move speed the MoveUp role commands vertically while this row holds, in every bond — 0 (the default) is no vertical thrust at all, 1 is fully isotropic. A non-Medium row commanding thrust takes the vertical channel outright for the tick, clearing the ballistic carry; a medium row folds it into the medium's own displacement before that law's convergence runs.
   */
  thrust?: number;
  /**
   * What the row refills while held, or null for a row that restores nothing.
   */
  restore?: WorldHoldRestore | null;
  /**
   * The gate that must hold for the row to be taken or kept: facts, body registers, timers and held channels. null is a row with no condition of its own.
   */
  when?: ActionPredicateNullable2 | null;
  /**
   * How long a body standing on ground must keep driving into a face before OnDrive takes it, so brushing a wall is not a grab. A body in the air takes it at once. Zero, the default, takes it at once on the ground too.
   */
  driveSeconds?: number;
  /**
   * Height above the feet at which to guard the upper edge. Zero disables the edge guard.
   */
  edgeReach?: number;
  /**
   * Allowed change of face normal when tracking a surface.
   */
  trackDegrees?: number;
};

export type WorldHoldEnvelope = {
  /**
   * The terminal upward speed (u/s). Required for a Medium bond; refused (the arc never clamps a rise) for Gravity/Lift.
   */
  riseSpeed?: number | null;
  /**
   * The terminal downward speed (u/s) — a Gravity/Lift row's own terminal fall speed, or a Medium row's terminal sink speed.
   */
  sinkSpeed?: number;
};

export type WorldHoldGravity = {
  /**
   * The downward acceleration while rising (u/s²) — the floaty top of the arc.
   */
  rise: number;
  /**
   * The downward acceleration while falling (u/s²) — the snappy descent (heavier than the rise). The world's own solved gravity field, where one is authored, overrides the MAGNITUDE but keeps this row's rise-to-fall ratio as the arc's asymmetry.
   */
  fall: number;
};

export type WorldHoldMedium = {
  /**
   * The idle vertical drift velocity below the equilibrium band, signed (u/s).
   */
  idleDrift: number;
  /**
   * The equilibrium line's depth below the medium surface, and the band's half-width (u).
   */
  equilibriumOffset: number;
  /**
   * The proportional gain (1/s) the equilibrium error scales by to reach a target velocity inside the band or while recovering a breach above the surface.
   */
  settleRate: number;
};

export type WorldHoldRestore = {
  /**
   * The declared state.body slot name.
   */
  state: string;
  /**
   * The positive rate the slot fills at, per second.
   */
  ratePerSecond: number;
  /**
   * The gate that must hold for the slot to fill, or null to fill whenever the row holds. A fall row that restores only now(fact: Grounded) refills a body standing on any ground and not one in the air.
   */
  when?: ActionPredicateNullable2 | null;
};

export type WorldHoldSpend = {
  /**
   * The declared state.body slot name.
   */
  state: string;
  /**
   * The positive rate the slot drains at, per second, while the body is commanded to move.
   */
  ratePerSecond: number;
  /**
   * The rate the slot drains at, per second, while nothing is commanded: zero holds the slot where it is, so a climber hanging still tires no further. null drains at RatePerSecond whether the body moves or not.
   */
  restingRatePerSecond?: number | null;
};

export type WorldHostDefaults = {
  /**
   * Which boot shape the world composes — see WorldHostPresentation. Defaults to Windowed, so every world authored before this field existed boots byte-identically; the --headless CLI flag reflects None for a single run without editing the document.
   */
  presentation: WorldHostPresentation;
  /**
   * The window client width in pixels.
   */
  width: number;
  /**
   * The window client height in pixels.
   */
  height: number;
  /**
   * The preferred swapchain format: R8G8B8A8Unorm or B8G8R8A8Unorm, authored as r8g8b8a8 or b8g8r8a8.
   */
  surfaceFormat: GpuPixelFormat;
  /**
   * Whether the window enters borderless fullscreen when first shown.
   */
  fullscreen: boolean;
  /**
   * The swapchain presentation algorithm.
   */
  presentMode: PresentMode;
  /**
   * The boot present-pacing target in Hz; 0 selects automatic display pacing. The world.target live lever owns "now" thereafter.
   */
  targetHertz: number;
  /**
   * Seconds before the world auto-exits; 0 runs until the window is closed.
   */
  exitAfterSeconds: number;
  /**
   * The external-clock election policy, consumed at boot by the clock registry (which tolerates an unknown source id): null for the launcher's automatic election, or a non-whitespace source id / off. Shape-only validation (null or non-whitespace); the registry, not the validator, interprets the id.
   */
  genlock?: string | null;
  /**
   * The QUIC listen endpoint (host:port) the authoritative host binds for remote peer admission, or null to stay loopback-only (no socket ever opens). Durable configuration per the unification contract — the --listen CLI flag reflects it for a single run without editing the document. Shape-only validation (null or a non-whitespace host:port pair with a port 0..65535, where 0 binds any free port and the [world.listen: bound …] narration names the one bound); Server.WorldPeerHost is what actually parses and binds it.
   */
  listen?: string | null;
  /**
   * The QUIC endpoint at which this world's authority is reached when another world resolves it as a destination, or null when the authority is colocated with the resolver. Colocation short-circuits the authority transport; it does not select a separate transfer path.
   */
  authority?: string | null;
  /**
   * The authenticated federation subject expected at Authority. Authored independently of its transport endpoint; required when resolving a remote destination.
   */
  authorityNamespace?: string | null;
  /**
   * The preferred graphics backend (Auto is OS-portable), or null when BackendRow reads it from a row — omitting both reads as Auto.
   */
  backend?: WorldBackendPreference | null;
  /**
   * A scalar kind=Text state row whose slot names the backend token, read at boot after state first-fills. Declaring this beside a literal Backend is refused. This boot-only site (HostBackend) writes the settled preference into Backend, clears this facet, and narrates the settlement on stderr. The source row retains its value and draw bookkeeping. Its natural spelling is a weighted text source over the backend tokens (auto/directx/ vulkan — a one-context Markov table with bound 1, the degenerate flat weighted draw), parsed through Parse at settle. A token naming no backend refuses by name. Drawing the name rather than an ordinal is deliberate: an ordinal draw over an enum silently re-points itself the day a member is inserted, and reads at the authoring site as a number nothing explains. Declared together with Backend it is refused by name — this record is a class, so presence is honestly observable here, unlike bodies.capacityRow's struct-typed site.
   */
  backendRow?: string | null;
  /**
   * The undo horizon, in journal entries: world.undo can never reach past this many trailing entries. Omission uses the bounded DefaultJournalDepth. Explicit 0 opts into unbounded history. At a positive depth, once the journal holds more than this many entries, the oldest ones fold forward into the base the journal already keeps (the same document-level replay world.undo performs, run forward), so a checkpoint restore and a replay from the new base plus the retained tail still reproduce the live definition bit-identically. The World's own entries ahead of the journal's first edit fold into the base at the end of the tick that edit lands on. world.status echoes the authored value; world.undo names it when a requested count reaches past what the horizon has kept.
   */
  journalDepth?: number;
  /**
   * The window title the OS shows in the caption bar, the taskbar, and Alt+Tab, or null for the engine's own. Shape-only validation (null or non-whitespace).
   */
  title?: string | null;
  /**
   * The window and taskbar icon: a .ico path resolved against the world document's own directory, or an absolute path taken as-is, so an author's icon travels beside their world file. null — and equally a path naming a file this OS cannot read as an icon — wears the host executable's own icon resource instead, which no world has to ship. Shape-only validation (null or non-whitespace); the platform window backend is what reads the file.
   */
  icon?: string | null;
  /**
   * The color space the swapchain asks the display for (boot-only): Srgb, the default, or an HDR one (Hdr10, ScRgb), which the swapchain takes only when the display reports it, falling back to SDR. The display encode writes the frame in the color space taken.
   */
  colorSpace?: DisplayColorSpace;
  /**
   * The luminance, in nits, SDR white shows at in an HDR output, the HUD included (boot-only), from SdrWhiteNits to MaxPaperWhiteNits, or null for SdrWhiteNits. An SDR output shows white at its own white level whatever this is.
   */
  paperWhiteNits?: number | null;
};

export type WorldHostPresentation = "Windowed" | "None" | "Offscreen";

export type WorldHudCursor = {
  /**
   * The cursor ray's hover reach in world units — how far into the world a pointer resolves a hovered row.
   */
  hoverRadius: number;
  /**
   * The drawn cursor's ring radius, pixels.
   */
  sizePx: number;
  /**
   * The bare cursor's core color role; hover lights the accent tier regardless, so Accent here makes the bare cursor and its hover indistinguishable.
   */
  role: WorldThemeRole;
  /**
   * The drawn cursor's visibility condition, or null for always.
   */
  visible?: OverlayPredicateNullable | null;
};

export type WorldHudDefaults = {
  /**
   * Whether the world-scope HUD panels render at all — a world-level kill switch independent of any individual panel's row (a diegetic reveal gate can flip this without editing every panel).
   */
  enabled: boolean;
  /**
   * The drawn pointer cursor's presentation policy, or null for no drawn cursor at all — the engine draws no cursor of its own; a world AUTHORS the policy or inherits its basis's. Whole-row replace semantics apply: a SetHudDefaults authored without it clears any earlier authored policy back to hidden.
   */
  cursor?: WorldHudCursor | null;
  /**
   * The visibility condition every world-scope panel is gated by, beside its own, or null for always.
   */
  visible?: OverlayPredicateNullable | null;
};

/**
 * One HUD element row inside a WorldHudPanel — a stable id (unique within the owning panel), its kind, its local rect, its color role, an authored literal string (meaningful for Text), and an optional binding into the closed HudBindingVocabulary (meaningful for Text and Gauge — a bound text element's live value replaces the authored literal; a bound gauge element's live value drives its fill; an unbound gauge draws empty).
 */
export type WorldHudElement = {
  /**
   * The element's stable id (unique within the owning panel — the world.row.set hud.panels/ .remove mutation address).
   */
  id: string;
  /**
   * The element's rendered kind.
   */
  kind: WorldHudElementKind;
  /**
   * The element's rect, normalized to the owning panel's local space.
   */
  rect: WorldHudRect;
  /**
   * The element's color role.
   */
  style: WorldHudStyleToken;
  /**
   * The authored literal string a Text element draws when neither Binding nor Template is set; ignored for Rect and Gauge. Omitted from the wire when null.
   */
  text?: string | null;
  /**
   * A closed HudBindingVocabulary token, or null for an unbound element. Refused alongside Template — exactly one live-value source, never both. Omitted from the wire when null.
   */
  binding?: string | null;
  /**
   * A Text element's template string — authored literal text interleaved with {token} placeholders, each a closed HudBindingVocabulary token resolved through the same operand path Binding uses (see HudTemplate for the brace/escape grammar). A richer binding source than Binding — many live facts composed into one string instead of one — never both on the same element. Ignored for Rect and Gauge (a gauge's fill is one fraction; it has no composed string to show). Omitted from the wire when null.
   */
  template?: string | null;
  /**
   * A Frame element's sampled frame — the same WorldFrameSource vocabulary a screen row or probe socket plugs into: a view, a probe, or any image producer (a camera, a capture, a map, a pattern), each read through the image a screen showing it reads. Required for Frame; refused on every other kind. Omitted from the wire when null.
   */
  source?: WorldFrameSource | null;
  /**
   * A Frame element's aspect-fit policy. Ignored for every other kind. Omitted from the wire at its default (Cover).
   */
  fit?: SourceFit;
  /**
   * Whether a Frame element flips its sampled frame horizontally — a face cam is conventionally mirrored. Ignored for every other kind. Omitted from the wire at its default (false).
   */
  mirror?: boolean;
  /**
   * A Frame element's corner-rounding radius, in pixels. Must be finite and non-negative. Ignored for every other kind. Omitted from the wire at its default (0).
   */
  radius?: number;
  /**
   * A Frame element's sampled-frame alpha, in [0, 1]. Ignored for every other kind.
   */
  opacity?: number;
  /**
   * A Frame element's ranked source candidates — a portrait that shows the speaking character, else the webcam when the player chose it, else the seat's own avatar. Refused beside Source: a bare Source is exactly a one-entry list with no condition. At most MaxFrameCandidatesPerElement entries, every one counted toward MaxFrameSources.
   */
  sources?: (WorldHudFrameCandidate | null)[] | null;
  /**
   * How long a Frame element cross-fades when its winning candidate changes; 0 cuts. Finite and non-negative.
   */
  fadeSeconds?: number;
  /**
   * Optional Text voice. Speaks the resolved literal, binding or template once on visible arrival or change, and stops when hidden. Both patchId and cadenceTicks are required here.
   */
  voice?: WorldVoiceProfile | null;
  /**
   * The recent samples a Plot requests; counted against the panel's bar reservation.
   */
  plotSamples?: number;
  /**
   * The plot's lower bound, in the reading's units.
   */
  plotMin?: number;
  /**
   * The plot's upper bound, strictly above PlotMin.
   */
  plotMax?: number;
  /**
   * An optional constant reference line in the reading's units.
   */
  plotReference?: number | null;
  /**
   * An optional reading binding for a live reference line, instead of PlotReference.
   */
  plotReferenceBinding?: string | null;
  /**
   * Whether a text element's resolved text is read as markup: [wave], [shake], [caret at=3] and the other effect tags of Puck.Text style each glyph, and a placeholder may supply a tag's name or a parameter's value. Absent, brackets are ordinary text.
   */
  markup?: boolean;
};

/**
 * A WorldHudElement's rendered kind — the schema→render expansion cost differs per kind (see WorldHudCapacity).
 */
export type WorldHudElementKind = "Rect" | "Text" | "Gauge" | "Plot" | "Frame";

export type WorldHudElementList = (WorldHudElement | null)[];

/**
 * One ranked source candidate of a Frame element: the frame shown while When holds. Candidates are walked in authored order every frame and the first holding one wins; a null predicate always holds, so the last row is the default.
 */
export type WorldHudFrameCandidate = {
  /**
   * The sampled frame while this candidate wins.
   */
  source: WorldFrameSourceNonNullable;
  /**
   * The condition, evaluated for the panel's seat.
   */
  when?: OverlayPredicateNullable | null;
};

/**
 * Where a WorldHudPanel draws relative to the five first-party overlay writers (the console panel, binding bars, gizmos, editor HUD, and toast) — the banded pipeline's ordering key.
 */
export type WorldHudLayer = "Under" | "Over" | "Replace";

/**
 * One HUD panel row — a stable id (unique within the section), a normalized viewport rect in screen space, which band it draws in, its chrome style, and its child elements. WorldMutation.UpsertHudPanel carries the whole row (elements included) as one cross-row transaction boundary; WorldMutation.UpsertHudElement/ WorldMutation.RemoveHudElement read-modify-write a single element within an already-declared panel.
 */
export type WorldHudPanel = {
  /**
   * The panel's stable id (unique within the section — the world.row.set hud.panels/world.row.remove hud.panels mutation address).
   */
  id: string;
  /**
   * The panel's viewport rect, normalized to screen space.
   */
  rect: WorldHudRect;
  /**
   * Which band the panel draws in.
   */
  layer: WorldHudLayer;
  /**
   * The panel's chrome recipe.
   */
  style: WorldHudPanelStyle;
  /**
   * The panel's visibility condition over presentation facts, or null for always.
   */
  visible?: OverlayPredicateNullable | null;
  /**
   * Gets the panel's child elements. Absent and empty read identically to every consumer, and the coalesce lives in the accessor so no caller grows its own; every other list-valued row member that reads absent as empty cites this one.
   */
  elements: WorldHudElementList;
};

/**
 * A WorldHudPanel's chrome recipe — the authored twin of Puck.Overlays.OverlayPanelStyle (Puck.World.Schema must not reference Puck.Overlays; the renderer maps this token to the concrete style).
 */
export type WorldHudPanelStyle = "Panel" | "Strip" | "Chip";

/**
 * A normalized rect (origin top-left, Y down) — a WorldHudPanel's rect is in screen space [0, 1] × [0, 1]; a WorldHudElement's rect is in its owning panel's local [0, 1] × [0, 1] space.
 */
export type WorldHudRect = {
  /**
   * The rect's left edge, normalized.
   */
  x?: number;
  /**
   * The rect's top edge, normalized.
   */
  y?: number;
  /**
   * The rect's width, normalized — must be positive.
   */
  width?: number;
  /**
   * The rect's height, normalized — must be positive.
   */
  height?: number;
};

export type WorldHudSection = {
  /**
   * Gets the section defaults. Absent reads as InertDefaults, coalesced in the accessor as Elements is.
   */
  defaults?: WorldHudDefaults | null;
  /**
   * Gets the authored world-scope panels. The absence-coalesce lives in the accessor for the same reason Elements's does.
   */
  panels?: (WorldHudPanel | null)[] | null;
};

/**
 * A WorldHudElement's color role — a curated authored subset of Puck.Overlays.OverlayColorRole (Puck.World.Schema must not reference Puck.Overlays; the renderer maps this token to the concrete role).
 */
export type WorldHudStyleToken = "Primary" | "Dim" | "Accent" | "Positive" | "Warning" | "Danger";

export type WorldIconBadgeOverride = {
  /**
   * The controller family name.
   */
  family: string;
  /**
   * The icon name this family shows instead of the row's default.
   */
  icon: string;
};

export type WorldIconBadgeRow = {
  /**
   * The physical control's input source id (gamepad.buttonSouth, gamepad.leftTrigger, mouse.button1, …).
   */
  source: string;
  /**
   * The default icon name.
   */
  icon: string;
  /**
   * Family-specific overrides — ABSENT resolves to none.
   */
  overrides?: (WorldIconBadgeOverride | null)[] | null;
};

export type WorldIconGlyphRef = {
  /**
   * The font id (WorldIconFontCatalog).
   */
  font: string;
  /**
   * The glyph spelling: one literal character, or U+XXXX.
   */
  glyph: string;
};

export type WorldIconRow = {
  /**
   * The stable icon name.
   */
  name: string;
  /**
   * The glyph content, or null when this row carries Label instead.
   */
  glyph?: WorldIconGlyphRef | null;
  /**
   * The short text content, or null when this row carries Glyph instead.
   */
  label?: string | null;
};

export type WorldIconographySection = {
  /**
   * The icon rows.
   */
  rows?: (WorldIconRow | null)[] | null;
  /**
   * The badge-mapping rows.
   */
  badges?: (WorldIconBadgeRow | null)[] | null;
};

export type WorldIdentityDefinition = {
  /**
   * The stable owned-world id.
   */
  id: SafeName;
  /**
   * The display name.
   */
  name: string;
  /**
   * The body color as #RRGGBB.
   */
  color: string;
  /**
   * The fixed state row supplying locomotion speed.
   */
  moveSpeedState: CellName;
  /**
   * The fixed state row supplying turn speed.
   */
  turnSpeedState: CellName;
  /**
   * Machine/device state-slot references used for controller pre-selection.
   */
  controllers?: (WorldControllerStateSlots | null)[] | null;
  /**
   * The identity's authored voice-babble selectors, or null for none (see WorldVoiceProfile).
   */
  voice?: WorldVoiceProfile | null;
  /**
   * The facts row this identity carries and its capacity, or null for Default.
   */
  facts?: WorldIdentityFacts | null;
  /**
   * The content key of the avatar module the identity claims (Key), or null for none: the world a body enters then seats it in its own avatar.
   */
  avatar?: string | null;
  /**
   * Gets the immutable travel classes of the identity's crossing pools.
   */
  travel?: (WorldIdentityPool | null)[] | null;
  /**
   * Gets the immutable list of home-scoped facts and pools.
   */
  homeScoped?: CellName[] | null;
};

export type WorldIdentityFacts = {
  /**
   * The keyed Int row on the identity's document holding the facts.
   */
  state: CellName;
  /**
   * How many distinct facts the row holds; a write past it refuses by name.
   */
  capacity: number;
};

export type WorldIdentityPool = {
  /**
   * The pool's name on the identity's document.
   */
  pool: CellName;
  /**
   * Its travel class.
   */
  class: WorldIdentityTravel;
};

/**
 * One field an identity record effect writes: exactly one of a numeric literal (stored as the field's own kind: an integer, a fixed-point value, or a flag of 0 or 1), a numeric expression evaluated in fixed point when the effect fires (a Fixed field keeps its fraction, an Int field refuses a value with one, a flag reads nonzero as 1), a text literal, or the id of the identity another body drives under (a text field), read when the effect fires.
 */
export type WorldIdentityRecordValue = {
  /**
   * The record field.
   */
  field: string;
  /**
   * The numeric literal.
   */
  value?: number | null;
  /**
   * The numeric expression.
   */
  expression?: ExpressionProgramNonNullable2;
  /**
   * The text literal.
   */
  text?: string | null;
  /**
   * The body whose identity's id the field holds — an index, a $cell: indirection, or a bound key; a body driving under no identity refuses the firing.
   */
  identityOf?: StateChannelRefNonNullable;
};

export type WorldIdentitySeed = {
  /**
   * The stable profile id.
   */
  id: SafeName;
  /**
   * The display name.
   */
  name: string;
  /**
   * The body color as #RRGGBB.
   */
  color: string;
};

export type WorldIdentityTravel = "Home" | "Crossing";

export type WorldImport = {
  /**
   * The fragment's file path, resolved against the importing document's own directory exactly like basis.
   */
  document: string;
  /**
   * The alias, or null to compose the fragment's names unchanged. An alias is a bare identifier — a letter or underscore, then letters, digits, and underscores — so it heads the generated name alias$name each of the fragment's declarations composes as, and a source reads it as alias.name (TryValidateAlias).
   */
  as?: string | null;
  /**
   * Whether ordinary imports refine this fragment as a lower layer.
   */
  defaults?: boolean;
};

export type WorldInputConditionalKeep = {
  /**
   * Additional same-meaning actions.
   */
  keep: (string | null)[];
  /**
   * Required selections in the old tuple; omitted families are unconstrained.
   */
  from?: {
    [k: string]: string | null;
  } | null;
  /**
   * Required selections in the new tuple; omitted families are unconstrained.
   */
  to?: {
    [k: string]: string | null;
  } | null;
};

export type WorldInputCrossing = {
  /**
   * Pattern-visible crossing name.
   */
  name: string;
  /**
   * Declared normalized axis.
   */
  channel: string;
  /**
   * Threshold which enters the predicate.
   */
  press: number;
  /**
   * Threshold which leaves the predicate.
   */
  release: number;
  /**
   * One for increasing and minus one for decreasing values.
   */
  direction?: number;
  /**
   * Optional authoritative body counter whose sign orients this axis at admission. Zero has no facing and cannot enter the crossing. History retains the resolved crossing, not a later counter read.
   */
  facingState?: string | null;
};

export type WorldInputEventKind = "Press" | "Release" | "AxisSample" | "Text" | "AxisCrossing" | "Cancel";

export type WorldInputHistory = {
  /**
   * How long an admitted event remains eligible.
   */
  retentionSeconds?: number;
  /**
   * Ring capacity, allocated when the owner is admitted.
   */
  eventCapacity?: number;
  /**
   * Atomic per-step ingress bound, including derived crossings.
   */
  maximumEventsPerStep?: number;
  /**
   * Capture horizon behind the next open interval.
   */
  maximumLatenessSeconds?: number;
  /**
   * Absolute calibration bound.
   */
  calibrationLimitSeconds?: number;
  /**
   * Which recorded time rules use.
   */
  judgement?: WorldInputJudgement;
  /**
   * Named threshold/hysteresis predicates over ordered samples.
   */
  crossings?: (WorldInputCrossing | null)[] | null;
};

export type WorldInputHoldAuthoring = {
  ceilingSeconds: number;
  lowerAfterSeconds: number;
  defaultSeconds: number;
  equalizeByDefault: boolean;
  participants: (WorldInputHoldParticipantAuthoring | null)[];
};

export type WorldInputHoldParticipantAuthoring = {
  bodyIndex: number;
  seconds: number;
  equalized: boolean;
};

export type WorldInputJudgement = "Capture" | "Admission";

export type WorldInputModeFamily = {
  /**
   * Family name.
   */
  name: string;
  /**
   * Authoritative source of the selection.
   */
  selector: WorldInputModeSelector;
  /**
   * Selection for an owner without the selector's subject.
   */
  default: string;
  /**
   * Finite named states.
   */
  states: (WorldInputModeState | null)[];
  /**
   * Selections which suppress this family's actions.
   */
  suspendedBy?: (WorldInputModeSuppression | null)[] | null;
  /**
   * Directed keep sets; omission releases every action.
   */
  transitions?: (WorldInputModeTransition | null)[] | null;
};

export type WorldInputModeRange = {
  /**
   * Lower endpoint in the register's units.
   */
  minimum: number;
  /**
   * Upper endpoint in the register's units.
   */
  maximum: number;
};

export type WorldInputModeSelector = {
  /**
   * The state owner.
   */
  kind: WorldInputModeSelectorKind;
  /**
   * Body register or seat state family, when required by the kind.
   */
  name?: string | null;
};

export type WorldInputModeSelectorKind = "ActiveKit" | "Engagement" | "BodyState" | "SeatState";

export type WorldInputModeState = {
  /**
   * Stable state name.
   */
  name: string;
  /**
   * Eligible logical action names.
   */
  channels: (string | null)[];
  /**
   * Discrete selector values.
   */
  values?: (string | null)[] | null;
  /**
   * Inclusive Q48.16 ranges; adjacent endpoints differ by one raw unit.
   */
  ranges?: (WorldInputModeRange | null)[] | null;
};

export type WorldInputModeSuppression = {
  /**
   * Other family.
   */
  family: string;
  /**
   * Selections which suppress this family's channels.
   */
  states: (string | null)[];
};

export type WorldInputModeTransition = {
  /**
   * Old state.
   */
  from: string;
  /**
   * New state.
   */
  to: string;
  /**
   * Same-meaning held actions allowed to continue.
   */
  keep: (string | null)[];
  /**
   * Additional continuing actions when the old and new tuples match authored selections.
   */
  conditionalKeep?: (WorldInputConditionalKeep | null)[] | null;
};

export type WorldInputModes = {
  /**
   * Actions eligible in every tuple.
   */
  global: (string | null)[];
  /**
   * Independent selectors, ordered canonically by name at compilation.
   */
  families: (WorldInputModeFamily | null)[];
  /**
   * The complete allowed tuples, keyed by family; absence admits the Cartesian product.
   */
  combinations?: ({
    [k: string]: string | null;
  } | null)[] | null;
};

export type WorldInputPattern = {
  name: string;
  steps: (WorldInputPatternStep | null)[];
  maximumDurationSeconds?: number | null;
  maximumGapSeconds?: number | null;
  bufferTicks?: number | null;
  held?: (string | null)[] | null;
  consumptionGroup?: string | null;
};

export type WorldInputPatternStep = {
  channel: string;
  kind?: WorldInputEventKind;
  rawValue?: number | null;
  crossing?: string | null;
  simultaneousGroup?: string | null;
  toleranceSeconds?: number;
  minimumTickGap?: number;
  maximumTickGap?: number | null;
};

export type WorldInteraction = {
  /**
   * The interaction's stable name — unique within the section (a separate namespace from Name, so the two may coincide without colliding). A CellName, never $-prefixed — that prefix marks what the engine mints, and nothing mints an interaction.
   */
  name: CellName;
  /**
   * A property name, validated against the declared properties registry — every body whose cell in that keyed row reads nonzero is a left carrier.
   */
  left: string;
  /**
   * For Distance, a second property name, validated the same way as Left. For Region, a placement id carrying a region facet — validated against the declared placements section instead, never against the property registry.
   */
  right: string;
  /**
   * How the two operands' coming-together is detected.
   */
  coOccurrence: WorldInteractionCoOccurrence;
  /**
   * The distance threshold, for Distance alone — an exact JSON decimal lowered directly to deterministic fixed point, with no binary32 intermediate. Ignored (and unchecked) under Region.
   */
  range: number;
  /**
   * The effects applied in order when the interaction fires — see this type's remarks.
   */
  effects: (ActionEffect | null)[];
  /**
   * Whether the interaction fires every tick the co-occurrence holds For a distance interaction, at most this many right carriers per left carrier — the nearest first, ties broken by the lower body index — or null for every carrier in range. The work sheet prices the pair count at this budget. (Level) or once per crossing (Edge, the default — an interaction that transforms/spawns/despawns almost always wants Edge, for the same reason a rule that writes a row does: level-firing a spawn is a journal entry every tick the co-occurrence holds).
   */
  mode?: ActionTriggerMode;
  neighbours?: number | null;
};

export type WorldInteractionCoOccurrence = "Distance" | "Region";

export type WorldInteractionsSection = {
  /**
   * The declared interaction rows, in authoring/evaluation order.
   */
  interactions: (WorldInteraction | null)[];
};

/**
 * Where a parent places its children along an axis when they leave room over.
 */
export type WorldInterfaceAlignment = "Start" | "Center" | "End" | "Spread";

export type WorldInterfaceList = {
  /**
   * The list's name, unique within its surface.
   */
  id: string;
  /**
   * The words, indexed from 0.
   */
  items: (string | null)[];
};

/**
 * One node of an interface surface's tree. Which members a node reads follows its Kind, and a member its kind does not read is refused, so one record carries every kind.
 */
export type WorldInterfaceNode = {
  /**
   * The node's id, unique among its siblings: a node's instance id is the path of ids from its surface's root, a collection's instance adding its cell's key, or a back's place.
   */
  id: string;
  /**
   * What the node is.
   */
  kind: WorldInterfaceNodeKind;
  /**
   * The node's width, or null to fit its content.
   */
  width?: WorldInterfaceSize | null;
  /**
   * The node's height, or null to fit its content.
   */
  height?: WorldInterfaceSize | null;
  /**
   * The room inside the node's edges before its children, in logical units.
   */
  padding?: number;
  /**
   * The room between consecutive children along the main axis, in logical units; negative overlaps them, as a fanned hand does.
   */
  gap?: number;
  /**
   * Where the children sit along the main axis when they leave room over.
   */
  justify?: WorldInterfaceAlignment;
  /**
   * Where each child sits across the axis when it does not fill it.
   */
  align?: WorldInterfaceAlignment;
  /**
   * Whether a collection lays its instances out left to right (true) or top to bottom.
   */
  across?: boolean;
  /**
   * The row a collection repeats its child over, as its reader reads it.
   */
  row?: string | null;
  /**
   * How many of a collection's cells it shows, counted back from the row's last (a pile's top cards), or 0 for every cell.
   */
  last?: number;
  /**
   * A text node's template, read as WorldInterfaceTemplate reads every template.
   */
  template?: string | null;
  /**
   * A text node's em, in logical units.
   */
  fontSize?: number;
  /**
   * A text node's colour, or a box's fill: a literal colour or a state.row.key reference to a text cell holding one.
   */
  ink?: string | null;
  /**
   * An image node's creation name, a template ({faces[$key]} picks a card's face from a surface list); a node whose name fills empty draws nothing.
   */
  image?: string | null;
  /**
   * A box's outline colour, or null for none.
   */
  stroke?: string | null;
  /**
   * A box's outline width, in logical units.
   */
  strokeWidth?: number;
  /**
   * A box's corner radius, in logical units.
   */
  radius?: number;
  /**
   * A button's cell write.
   */
  write?: WorldInterfaceWrite | null;
  /**
   * The name a screen reader reads for the node, a template; a button without one reads its text children, and a label that fills empty reads nothing.
   */
  label?: string | null;
  /**
   * The condition the node shows under, or null for always.
   */
  when?: WorldPlacementResponseCondition | null;
  children?: WorldInterfaceNodeList | null;
};

/**
 * What a WorldInterfaceNode is: how it lays its children out, or what it draws.
 */
export type WorldInterfaceNodeKind = "Column" | "Row" | "Stack" | "Collection" | "Text" | "Image" | "Box" | "Button";

export type WorldInterfaceNodeList = (WorldInterfaceNode | null)[];

export type WorldInterfaceSection = {
  /**
   * Gets the authored surfaces, coalesced in the accessor as Elements is.
   */
  surfaces?: (WorldInterfaceSurface | null)[] | null;
};

export type WorldInterfaceSize = {
  /**
   * How the node takes up the axis.
   */
  sizing?: WorldInterfaceSizing;
  /**
   * The length in logical units for Fixed, which requires it; the weight for Fill, 1 when absent; refused for Fit.
   */
  value?: number | null;
};

/**
 * How a node takes up its parent's main axis or its cross axis.
 */
export type WorldInterfaceSizing = "Fit" | "Fill" | "Fixed";

export type WorldInterfaceSurface = {
  /**
   * The surface's id, unique within the section; a host asks for a surface by it.
   */
  id: string;
  /**
   * The tree's root node.
   */
  root: WorldInterfaceNode;
  /**
   * The surface's design width in logical units: a host scales the tree so this many units span its viewport's width, and lays it out to the viewport's height at that scale.
   */
  width?: number;
  /**
   * Gets the surface's lists, coalesced in the accessor as Elements is.
   */
  lists?: (WorldInterfaceList | null)[] | null;
};

/**
 * The cell write a Button dispatches when its reader taps it, the write a seat makes from the console: each member a template its bindings fill ({$key}, {state.row.key}).
 */
export type WorldInterfaceWrite = {
  /**
   * The row's name.
   */
  row: string;
  /**
   * The cell's key.
   */
  key: string;
  /**
   * The value, in the row's console spelling.
   */
  value: string;
};

export type WorldKeyLightRow = {
  /**
   * The row's stable id, unique within the section.
   */
  id: string;
  /**
   * The color the row's keys take.
   */
  color: BindableColor;
  /**
   * Keyboard input source ids (keyboard.a, keyboard.space).
   */
  keys?: (string | null)[] | null;
  /**
   * Binding entry ids: the keyboard sources the seat's active page binds each entry to, so the lamps follow a page change and a player's rebinding.
   */
  bound?: (string | null)[] | null;
  /**
   * A Unicode scalar value, usually a state cell: the key that types it lights, and a letter lights its key whatever its case. A value no key types (zero included) lights nothing.
   */
  character?: BindableScalar;
  /**
   * The row paints while this is positive; absent, it always paints.
   */
  lit?: BindableScalar;
  /**
   * The row is dimmed by UnavailableScale while this is not positive; absent, it is never dimmed.
   */
  available?: BindableScalar;
  /**
   * The row's keys flash each time this changes to a new value after it is first read.
   */
  flashSignal?: BindableScalar;
  /**
   * The color the row's flash starts from; absent, the section's Flash.
   */
  flashColor?: BindableColor;
  /**
   * The seat whose keyboard the row lights (seat1..seat4), or null for every local seat that holds one.
   */
  seat?: string | null;
};

export type WorldKeyLightSection = {
  /**
   * The color of every key no lit row names.
   */
  idle: BindableColor;
  /**
   * The color a flashing key starts from when its row authors no flash color of its own.
   */
  flash: BindableColor;
  /**
   * The color of a held chord modifier's key.
   */
  modifier: BindableColor;
  /**
   * The brightness, in [0, 1], a row's color keeps while the row is unavailable.
   */
  unavailableScale?: number;
  /**
   * The seconds a flash takes to fade back to the key's own color. Positive, at most MaxFlashSeconds.
   */
  flashSeconds?: number;
  /**
   * The rows, in paint order.
   */
  rows?: (WorldKeyLightRow | null)[] | null;
};

export type WorldKit = {
  name: string;
  bodyMotionProgram: string;
  motion: WorldMotion;
  producers?: {
    [k: string]: BodyProgramParameters | null;
  } | null;
  actions?: {
    [k: string]: ActionSpec | null;
  } | null;
  collider?: WorldCollider | null;
  bodyContact?: WorldBodyContactMode;
  mass?: number;
  rigid?: WorldRigid | null;
  carry?: WorldCarry | null;
  tether?: WorldTether | null;
  pad?: {
    [k: string]: WorldPadElement;
  } | null;
  autonomy?: WorldAutonomyCadence | null;
  mount?: WorldMount | null;
  pushCompliance?: number;
  inertialMass?: number;
};

export type WorldKitsSection = {
  /**
   * The declared kits, in order.
   */
  rows?: (WorldKit | null)[] | null;
  /**
   * The kit→entity assignment policy — ABSENT resolves to Default.
   */
  assignment?: WorldRowAssignment | null;
};

export type WorldLatticeFill = WorldLatticeFillRect | WorldLatticeFillNoise | WorldLatticeFillScatter | WorldLatticeFillStroke | WorldLatticeFillDraw | WorldLatticeFillCover | null;

export type WorldLatticeFillCover = {
  $type?: "cover";
  /**
   * The world Y limit of the search, in metres.
   */
  top: number;
  /**
   * Gets the filled row's name -- compile-stamped, never authored inside a trait.
   */
  field?: string;
};

export type WorldLatticeFillDraw = {
  $type?: "draw";
  /**
   * A declared generators row, or null when Generator is inlined.
   */
  source?: CellName | null;
  /**
   * An inline numeric source, or null when Source is named.
   */
  generator?: StateGenerator | null;
  /**
   * Gets the filled row's name -- compile-stamped, never authored inside a trait.
   */
  field?: string;
};

export type WorldLatticeFillNoise = {
  $type?: "noise";
  /**
   * The peak value written inside a patch.
   */
  value: number;
  /**
   * Lattice cells per noise cell reciprocal -- noise-cell edge in CELLS (e.g. 8 = one noise cell spans 8 lattice cells). At least 1.
   */
  frequency: number;
  /**
   * The patch admission level in [0, 1); higher = sparser patches.
   */
  threshold: number;
  /**
   * Octave count, 1..4.
   */
  octaves: number;
  /**
   * The hash seed, folded with the world seed.
   */
  seed?: number;
  /**
   * Gets the filled row's name -- compile-stamped, never authored inside a trait.
   */
  field?: string;
};

export type WorldLatticeFillRect = {
  $type?: "rect";
  /**
   * The value written.
   */
  value: number;
  /**
   * The rectangle's least X, world units.
   */
  minX: number;
  /**
   * The rectangle's least Z, world units.
   */
  minZ: number;
  /**
   * The rectangle's greatest X, world units.
   */
  maxX: number;
  /**
   * The rectangle's greatest Z, world units.
   */
  maxZ: number;
  /**
   * Gets the filled row's name -- compile-stamped, never authored inside a trait.
   */
  field?: string;
};

export type WorldLatticeFillScatter = {
  $type?: "scatter";
  /**
   * The value written inside each disc.
   */
  value: number;
  /**
   * The scatter block edge in CELLS (at least 2).
   */
  spacing: number;
  /**
   * The disc radius in CELLS (at least 1; must leave the disc inside its block's jitter envelope, refused otherwise).
   */
  radius?: number;
  /**
   * The hash seed, folded with the world seed.
   */
  seed?: number;
  /**
   * Gets the filled row's name -- compile-stamped, never authored inside a trait.
   */
  field?: string;
};

export type WorldLatticeFillStroke = {
  $type?: "stroke";
  /**
   * The core's whole width, in world units; positive.
   */
  width: number;
  /**
   * The constant value along the stroke's core when no point values are supplied.
   */
  value?: number | null;
  /**
   * The soft edge's width beyond each side of the core, in world units; zero for a hard edge.
   */
  falloff?: number;
  /**
   * Gets the path's points in world units, only X and Z read.
   */
  points: [number, number, number][];
  /**
   * Gets the optional values at the path's points.
   */
  values?: number[] | null;
  /**
   * Gets the filled row's name -- compile-stamped, never authored inside a trait.
   */
  field?: string;
};

export type WorldLatticeMedium = Record<string, never>;

export type WorldLatticeScalar = unknown;

export type WorldLook = {
  /**
   * The look's stable kebab-case name, authored literally or through a Text state cell; it is unique within the definition and assignable by the look table.
   */
  name: DocumentIdentifier;
  /**
   * Where the appearance resolves from (an authored creation or an empty appearance).
   */
  source: WorldLookSource;
  /**
   * The uniform render scale. Appearance only — it does not resize the body's motion tuning or its collision volume.
   */
  scale: number;
  /**
   * How the look animates with the body (see WorldLookMotion).
   */
  motion: WorldLookMotion;
  /**
   * The placement whose presentation includes this row, independent of its coordinates.
   */
  presentationFrame?: string | null;
  /**
   * Gets how a body's form changes on screen as it starts or stops wearing the look (see WorldFormTransition), or null, the default, for an instant switch.
   */
  transition?: WorldFormTransition | null;
  /**
   * Gets the look's attachment choices (see WorldLookAttachment), read in order, or null, the default, for none: a body wearing the look wears its creation composed with the attachment each choice's register picks, at runtime, and wears the creation alone where no choice picks one. Only a look whose source names a creation literally carries them.
   */
  attachments?: (WorldLookAttachment | null)[] | null;
};

export type WorldLookAttachment = {
  /**
   * The choice's name, unique within its look.
   */
  name: string;
  /**
   * The state.body counter whose value picks the case.
   */
  bodyState: string;
  /**
   * The value-to-attachment mapping, each value at most once. Cases of one choice are exclusive, so their attachments may share shape, driver and frame names with one another.
   */
  cases: (WorldLookAttachmentCase | null)[];
};

export type WorldLookAttachmentCase = {
  /**
   * The register value, a whole number; a counter holding a fraction matches no case.
   */
  value: number;
  /**
   * The attachment row (AttachesTo naming the look's creation) the value picks.
   */
  prototypeId: string;
};

export type WorldLookCue = {
  /**
   * The creation timeline frame's name.
   */
  frame: string;
  /**
   * How long the frame holds, seconds.
   */
  holdSeconds: number;
  /**
   * The shortest rest between self-fires, seconds, or null with MaxSeconds for a cue that never self-fires.
   */
  minSeconds?: number | null;
  /**
   * The longest rest between self-fires, seconds.
   */
  maxSeconds?: number | null;
};

export type WorldLookMotion = {
  /**
   * Whether a creation look replays its authored timeline on the render clock.
   */
  replayFrames?: boolean;
  /**
   * The creation timeline cadence when ReplayFrames is set.
   */
  secondsPerFrame?: number;
  /**
   * The creation look's cues (see WorldLookCue); a firing cue's frame overrides the replay cursor for its hold.
   */
  cues?: (WorldLookCue | null)[] | null;
  /**
   * The dynamics row a second-order follower drives the stamped ROOT through — the client's interpolated body pose is the target, the follower's output is what renders. null (the default) is today's behavior: the root follows the interpolated pose exactly, no lag.
   */
  dynamics?: string | null;
  /**
   * A creation part id to dynamics row map — each named part follows the root's own resolved transform with its own personality, layered ON TOP of Dynamics. Legitimate only on a creation source; each key must name a part the creation's own part table declares.
   */
  partDynamics?: {
    [k: string]: string | null;
  } | null;
  /**
   * A creation frame name to state.<row>[.<key>] map (a key that is exactly $body is the wearing body's index): the frame holds while its cell's stored value is nonzero, and the first holding frame in declaration order overrides the cue and replay cursor — a blink, a wince, a mouth shape the simulation schedules. Legitimate only on a creation source.
   */
  poses?: {
    [k: string]: string | null;
  } | null;
  /**
   * Up to four optional expressions, in x/y/z/w order. Missing entries read zero. Expressions read eased state; each consumer defines its own numeric range.
   */
  lanes?: ExpressionProgramNonNullable2[] | null;
};

export type WorldLookSource = WorldLookSourceNone | WorldLookSourceCreation | null;

export type WorldLookSourceCreation = {
  $type?: "creation";
  /**
   * The referenced Id, authored literally or through a Text state cell; it must resolve at validation.
   */
  prototypeId: DocumentIdentifier;
};

export type WorldLookSourceNone = {
  $type?: "none";
};

export type WorldLooksSection = {
  /**
   * The declared looks, in order.
   */
  rows?: (WorldLook | null)[] | null;
  /**
   * The look→entity assignment policy — ABSENT resolves to Default.
   */
  assignment?: WorldRowAssignment | null;
};

export type WorldMachine = {
  /**
   * The instance identity used by displays, controls, and hardware operations.
   */
  name: string;
  /**
   * The registered provider identifier.
   */
  engine: string;
  /**
   * The provider's versioned configuration, validated through its descriptor.
   */
  configuration: unknown;
  /**
   * Whether the host advances this instance. A stopped instance retains its hardware state.
   */
  running?: boolean;
  /**
   * Ordered hardware bindings, independent of any display.
   */
  memory?: (WorldMachineMemory | null)[] | null;
  /**
   * The optional standing cable endpoint owned by this machine instance.
   */
  cable?: WorldMachineCable | null;
  /**
   * The folders holding the content this device can swap to, in the order they are listed and searched, each relative to the declaring document (WorldDocumentPaths), or null for a device with no swappable content. A folder that does not exist on this machine is listed as absent, never refused, so a world can name a local folder that only some machines hold. machine.content lists the files in them the device's engine can mount (WorldMachineContentFolder) and machine.swap mounts one by name; nothing outside the folders is listed. Omitted from the wire when null.
   */
  contentFolders?: (string | null)[] | null;
  /**
   * Whether the device boots the default its ContentFolders name, when one names a file it can mount, in place of its configuration's authored content. A folder names its default in its own folder.json (SettingsFile), which the folder's owner writes (machine.default) and the boot and every world.reload read, so the default lives beside the content and no document names it. A device with no default set, or whose default is absent or unmountable, boots its authored content. Omitted from the wire when false.
   */
  preferFolderDefault?: boolean;
  /**
   * The state condition the host advances this instance under, or null to advance it on every tick Running allows. The tick evaluates it against the arena after the rule frame folds and before the machines step (Server.WorldTick.GateMachines), so a rule's write starts or stops the machine on the tick it lands, and a replay or a restored checkpoint derives the same gate from the same state: the gate is never stored. A gated-off instance keeps its hardware state, as a stopped one does, and costs no emulation while it waits. It reuses StateCondition, the reading placement responses, binding overlays and portals share. Omitted from the wire when null.
   */
  runsWhen?: WorldPlacementResponseConditionStateConditionNullable | null;
  /**
   * The state cell that selects which title of the machine's library it runs, or null for a machine whose content only its configuration, a folder default and operations decide. The library is the files of ContentFolders the engine can mount, in their listing order (TryTitle): the cell holding 0 runs the machine's own content, and n runs the library's n-th title. The tick reads the cell after the rule frame folds, beside RunsWhen (Server.WorldTick.GateMachines), and the host mounts a new selection on the tick it lands, so a rule that inserts a cartridge swaps the machine's content, a replay derives the same swaps from the same state, and no document mutation or provider operation is involved. The document always names the authored content (CaptureInstances reports it), so a title's name never enters the document, a capture or a tape. A selection naming no mountable title runs the machine's own content. Omitted from the wire when null.
   */
  contentBy?: WorldMachineContentSelector | null;
  /**
   * How far the machine's attention reaches, or null for a machine the host advances on every tick Running and RunsWhen allow, attended or not. A machine that authors one is advanced only on the ticks it is attended (WorldMachineAttention) and is suspended on every other: its clock stops, it keeps its hardware state, and it resumes from that state on the tick it is attended again. The tick decides it beside RunsWhen (Server.WorldTick.GateMachines), from authority state alone, so a replay or a restored checkpoint derives the same ticks: the verdict is never stored. Omitted from the wire when null.
   */
  attention?: WorldMachineAttention | null;
  /**
   * How a client presenting the world from another authority is shown the machine: run from its inputs (the default), sent its pictures, or not shown. A client that runs a machine holds its whole memory and every pad input to it, so a machine that keeps a secret in memory is authored as pictures or hidden. Omitted from the wire when it is the default.
   */
  remote?: WorldMachineRemote;
};

export type WorldMachineAttention = {
  /**
   * The distance in metres, finite and positive.
   */
  within: number;
  /**
   * How far behind a screen's face a body still attends it, in metres, finite and at least zero, or null for a machine attended from every side. A screen's face looks along its Right crossed with its Up (FixedFacing), and a body stands behind it by the distance from its position to the face's plane, so an allowance of about a body's height keeps a body beside or just behind the screen attending it. A screen a placement carries is attended by its holder whichever way it faces. Omitted from the wire when null.
   */
  behind?: number | null;
  /**
   * The place a body must stand inside to attend the machine: the id of a placement carrying a region facet (WorldPlacementRegion), such as the room or storey the screens stand in, or null for a machine attended wherever the body stands. A body outside the place attends nothing at any distance, so a screen behind a wall runs for no one who cannot see it; inside it, Within and Behind decide. Inside is the region's own occupancy as the world-events feed sensed it this tick (the same latches a rule's region(...) reads), so it is authority state. A participant engaged on a screen attends it wherever its body stands. Omitted from the wire when null.
   */
  region?: string | null;
};

export type WorldMachineCable = {
  /**
   * The cable's stable kebab-case name, shared by every plugged port.
   */
  name: string;
  /**
   * This machine's 0-based place in cable order — contiguous across the cable's ports (validated), and what decides the linking engine's deterministic player order.
   */
  position: number;
};

export type WorldMachineContentSelector = {
  /**
   * The state row read; any declared numeric row (never Text).
   */
  state: string;
  /**
   * The cell inside State, or null for its slot cell; refused when the row is keyed and this is absent, or unkeyed and this is present.
   */
  key?: string | null;
  /**
   * The first title of the library's tail that a selection past the library's end folds into, or null for none: a selection n at or past it runs title WrapFrom + (n - WrapFrom) mod (count - WrapFrom + 1), so a title inside the tail runs as itself and any larger number lands on one. A world that does not know how many titles a local folder holds draws a large number (a seeded draw) and lets the library decide; a library with no title at or past it runs the machine's own content, as any unmatched selection does. Refused below 1.
   */
  wrapFrom?: number | null;
};

export type WorldMachineMemory = {
  /**
   * The binding identity within its machine.
   */
  name: string;
  /**
   * Whether values enter or leave world state.
   */
  direction: WorldMachineMemoryDirection;
  /**
   * The provider's hardware address space.
   */
  space: string;
  /**
   * The signed or unsigned scalar format: i8/u8, i16/u16, i32/u32, or i64/u64.
   */
  format: string;
  /**
   * The world-state row.
   */
  row: string;
  /**
   * An unsigned raw address; mutually exclusive with Symbol.
   */
  address?: number | null;
  /**
   * An exported content symbol; mutually exclusive with Address.
   */
  symbol?: string | null;
  /**
   * The key of a table-shaped state row, or null for a slot.
   */
  key?: string | null;
  /**
   * inspect for reads; patch or bus for writes.
   */
  access?: string;
  /**
   * onChange or everyTick. Repeating a hardware-visible write requires explicit everyTick authoring.
   */
  update?: string;
  /**
   * checked by default; truncate explicitly admits narrowing and bit reinterpretation.
   */
  conversion?: string;
};

export type WorldMachineMemoryDirection = "Read" | "Write";

export type WorldMachineRemote = "Inputs" | "Pictures" | "Hidden";

export type WorldMarkerRing = {
  /**
   * The source row field the ring radius reads. The only field Speakers admits is radius (Radius); a row that is not a bed draws no ring under this policy without refusing (v1's one closed field name — a future source kind names its own).
   */
  field: string;
};

export type WorldMarkerRow = {
  /**
   * The row's stable id, unique within the section.
   */
  id: string;
  /**
   * Which rows (or literal point) this row projects a chip per.
   */
  source: WorldMarkerSource;
  /**
   * The icon name, resolved through icons.icons.
   */
  icon: string;
  /**
   * The row's look.
   */
  style: WorldMarkerStyle;
  /**
   * The radius-ring policy, or null for no ring.
   */
  ring?: WorldMarkerRing | null;
};

export type WorldMarkerSource = WorldMarkerSourceSpeakers | WorldMarkerSourcePoint | null;

export type WorldMarkerSourcePoint = {
  $type?: "point";
  /**
   * The marker's world position.
   */
  position: DocumentVector3;
};

export type WorldMarkerSourceSpeakers = {
  $type?: "speakers";
};

export type WorldMarkerStyle = {
  /**
   * The icon chip's opacity, in [0, 1].
   */
  chipAlpha: BindableScalar;
  /**
   * The icon chip's plate half-extent, px. Positive.
   */
  size: number;
  /**
   * The ring's stroke color. Required exactly when Ring is authored; omitted otherwise.
   */
  ringColor?: BindableColor;
  /**
   * The ring's opacity, in [0, 1]. Required exactly when Ring is authored; omitted otherwise.
   */
  ringAlpha?: BindableScalar;
};

export type WorldMarks = {
  /**
   * The row's id, unique within the section.
   */
  id: string;
  /**
   * The row draws while this reads positive for the seat's body.
   */
  when: BindableScalar;
  /**
   * The lattice, or null for none.
   */
  lattice?: WorldMarksLattice | null;
  /**
   * The cursor ring, drawn with a dot at its centre, or null for none.
   */
  cursor?: WorldMarksRing | null;
  /**
   * The mark ring, drawn under the cursor, or null for none.
   */
  mark?: WorldMarksRing | null;
  /**
   * The ghost of an aim's creation, or null for none.
   */
  ghost?: WorldMarksGhost | null;
};

export type WorldMarksGhost = {
  /**
   * The aim whose landing the ghost shows.
   */
  aim: string;
  /**
   * The ghost's screen coverage, in (0, 1]; below one it draws through a screen-door.
   */
  opacity?: number;
  /**
   * The colour the ghost is tinted toward; none keeps the creation's own.
   */
  color?: DocumentVector3;
  /**
   * How far that colour replaces the creation's own, from zero to one.
   */
  tint?: number;
  /**
   * The colour a refused ghost is tinted toward: one the seat may not place, or while Refused reads positive.
   */
  refusedColor?: DocumentVector3;
  /**
   * How far the refused colour replaces the creation's own, from zero to one.
   */
  refusedTint?: number;
  /**
   * The ghost reads refused while this reads positive.
   */
  refused?: BindableScalar;
};

export type WorldMarksLattice = {
  /**
   * The lattice draws while this reads positive.
   */
  shown: BindableScalar;
  /**
   * Where it draws: 0 on the surfaces, 1 on a plane following its aim's surface, 2 on a fixed plane (WorldMarksLatticeMode).
   */
  mode: BindableScalar;
  /**
   * The pitch on X, Y and Z, in metres; a component at or below zero draws no lines across that axis.
   */
  pitch: BindableScalar[];
  /**
   * The fixed plane's height, in metres.
   */
  planeY?: BindableScalar;
  /**
   * The aim whose surface a following plane rides.
   */
  aim?: string | null;
  /**
   * A placement (an id or a Text cell binding) whose own lattice of the same pitch draws about it in the reference look.
   */
  reference?: string | null;
  /**
   * How far the reference's lattice reaches about it, in multiples of its largest half extent, plus two pitches; positive.
   */
  referenceReach?: number;
  /**
   * The line's width, in output pixels; positive.
   */
  lineWidth?: number;
  /**
   * How the lines look; none draws white lines at half cover, every line alike, to any distance.
   */
  look?: WorldMarksLatticeLook | null;
};

export type WorldMarksLatticeLook = {
  /**
   * The lattice's line colour.
   */
  color: DocumentVector3;
  /**
   * The lattice's line opacity.
   */
  opacity: number;
  /**
   * The reference lattice's line colour.
   */
  referenceColor: DocumentVector3;
  /**
   * The reference lattice's line opacity.
   */
  referenceOpacity: number;
  /**
   * How many minor lines lie between major lines, which draw wider and at full strength while minor lines draw at half; zero or one draws every line alike.
   */
  majorEvery: number;
  /**
   * The distance from the view the lattice fades out at, in metres; zero never fades.
   */
  reach: number;
};

/**
 * A ring a seat's view draws on the surfaces about a footprint: an aim's, or a placement's.
 */
export type WorldMarksRing = {
  /**
   * The ring's display-linear colour.
   */
  color: DocumentVector3;
  /**
   * How far the ring covers the pixel under it, from zero to one.
   */
  opacity: number;
  /**
   * An aim: the ring stands where its creation would rest, sized to it, else about the placement its aim meets.
   */
  aim?: string | null;
  /**
   * A placement (an id or a Text cell binding): the ring stands about its footprint at its base, through the footprint's corners.
   */
  around?: string | null;
  /**
   * How much wider than the footprint's corners the ring stands; positive.
   */
  widen?: number;
};

export type WorldMemberIdentity = {
  /**
   * The identity issuer. It is non-empty and free of control characters.
   */
  issuer?: string;
  /**
   * The issuer's subject claim. It is non-empty and free of control characters.
   */
  subject?: string;
  /**
   * The optional validated world name for which the claim was attested.
   */
  world?: SafeName | null;
};

export type WorldMemberRef = {
  /**
   * The populated payload arm.
   */
  kind?: MemberRefKind;
  /**
   * The local principal, only for Local.
   */
  principal?: Principal | null;
  /**
   * The verified identity, only for Verified.
   */
  verified?: WorldMemberIdentity | null;
};

export type WorldMetadataAuthor = {
  /**
   * The author's display name.
   */
  name: string;
  /**
   * The author's object id, when the author chooses to attach one — see WorldObjectId. Authored, not authenticated: nothing here proves the name behind the id.
   */
  oid?: string | null;
};

export type WorldMetadataSection = {
  /**
   * The world's author-facing display name, distinct from its filename.
   */
  title?: string | null;
  /**
   * A free-form author description.
   */
  description?: string | null;
  /**
   * The credited authors.
   */
  authors?: (WorldMetadataAuthor | null)[] | null;
  /**
   * Free author vocabulary (genre, theme, whatever an author wants) — no built-in enum, the same posture Names already carries for a property name.
   */
  tags?: (string | null)[] | null;
  /**
   * A free-form author bag — see the type remarks for its two compose-time carve-outs.
   */
  custom?: {
    [k: string]: unknown;
  } | null;
};

export type WorldMotion = {
  /**
   * The kit's movement rate (see WorldSpeed).
   */
  speed: WorldSpeed;
  /**
   * The kit's steering rate (see WorldTurn).
   */
  turn: WorldTurn;
  /**
   * The ordered velocity-shaping table (see WorldShaping) the ShapeVelocity operation reads — the first row whose when gate opens governs. Required (non-empty) for a kit whose program selects ShapeVelocity; null for a kit whose program never shapes planar velocity through it (a free-flight kit that owns its whole velocity channel directly).
   */
  shaping?: (WorldShaping | null)[] | null;
  /**
   * Which frame MoveAdvance/MoveStrafe resolve in. Heading explicitly rotates the commanded planar target by the body's own integrated heading. World (the default) takes the two channels as axes already in world frame — the seat's client composes the camera yaw into the submitted intent before it ever reaches the wire, so the sim never reads a camera pose (determinism: no camera state enters simulation). Aim is World to the sim; while the body is held up by a free hold the seat composes its camera's pitch as well, so a flier travels along its view ray.
   */
  moveFrame?: MotionMoveFrame;
  /**
   * Under a frame that submits world axes only (SubmitsWorldAxes): how the body's heading turns toward the way it is pushed while nothing else faces it — see WorldFacing. Omitted (null), only the Turn and Face roles and a faced point turn it.
   */
  facing?: WorldFacing | null;
  /**
   * The ordered list of what may hold this body — see WorldHold — read by the ResolveHold/ApplyHold operations. A Motion-kind kit authoring none refuses validation by name: the hold list is the only spelling of a vertical channel, so a kit with no vertical law of its own still authors one row of kind None.
   */
  holds?: (WorldHold | null)[] | null;
  /**
   * How fast a solved gravity field and a measured contact normal may each turn the body's up axis — see WorldUpTurnRates. Omitted (null) reproduces the engine's own steering rates exactly; read the effective rates from UpTurn.
   */
  upTurn?: WorldUpTurnRates | null;
  /**
   * The non-walkable contact witness's latch tuning — see WorldObstructionLatch. Omitted (null) reproduces the engine's own latch exactly; read the effective latch from Obstruction.
   */
  obstruction?: WorldObstructionLatch | null;
  /**
   * The greatest downward distance a grounded walker follows a surface across a crest, down a slope or off a small edge. Scaled with the body. Jumping and deliberate upward launches release support. Zero disables snapping; must be finite and non-negative.
   */
  groundSnap?: number;
  /**
   * The tallest riser, in world units scaled with the body, a grounded body walks up onto rather than stopping against (see FixedStepUp). A step the ordinary contact solve finds blocked is retried raised by this height, moved, and lowered back, and is kept only when it lands grounded on a walkable surface no higher than this above where it started. Read only by a program that owns the vertical contact channel, and never while the body is airborne or held by a pull. Zero, the default, never steps. Must be finite and non-negative, and a positive value must remain positive after Q48.16 compilation.
   */
  stepHeight?: number;
  /**
   * The live multipliers read by the motion program.
   */
  factors?: WorldMotionFactors | null;
  /**
   * How far, in metres, a body that takes this kit while its new collider is embedded in static geometry (leaving a volumeless kit inside a wall, or taking a taller form under a low ceiling) may be moved to the nearest pose where it is free: searched in sixty-fourths of this distance along the body's up first, then world X and Z, never down, with no sweep along the way, so a reach longer than the geometry about the body can set it past a ceiling or a wall. Zero, the default, moves it nowhere: the ordinary contact solve resolves it from where it stands. Must be finite and non-negative.
   */
  embedEscape?: number;
  /**
   * How a grade changes a grounded walk's speed — see WorldSlope. Omitted (null), a body walks along any walkable ground at the speed its drive asks, up a slope, down it or across it.
   */
  slope?: WorldSlope | null;
  /**
   * The plane a body of this kit moves in — see WorldMotionPlane. Omitted (null), nothing holds it to one.
   */
  plane?: WorldMotionPlane | null;
};

export type WorldMotionDefaults = {
  /**
   * Locomotion speed in world units per second — the profileless fallback a stand-in advances on (a seated player whose identity CLAIMS a rate reads that claim instead, live, so identity.motion stays real-time; an identity claiming none rides the kit's own rate).
   */
  moveSpeed?: number;
  /**
   * Turn speed in radians per second (the profileless fallback counterpart to MoveSpeed).
   */
  turnSpeed?: number;
  /**
   * The largest server-correction position error, in world units, that presentation may ease instead of snapping.
   */
  maxSmoothError?: number;
};

export type WorldMotionFactors = {
  speed?: string | null;
  launch?: string | null;
  gravity?: string | null;
  caps?: string | null;
  medium?: string | null;
  reach?: string | null;
};

export type WorldMotionPlane = {
  /**
   * The plane's normal in the world's frame, finite and nonzero; its length is not read.
   */
  normal: DocumentVector3;
  /**
   * Where the plane stands along its unit normal from the world's origin, in metres. Zero, the default, passes through the origin.
   */
  offset?: number;
};

export type WorldMount = {
  /**
   * Where the rider's origin is held, in the driven body's own axes at full scale.
   */
  seat: DocumentVector3;
  /**
   * Where the rider's origin is set down when it stops driving, in the same axes.
   */
  exit: DocumentVector3;
  /**
   * Optional interaction and reach for boarding the body.
   */
  board?: WorldMountBoard | null;
  /**
   * The camera program a seat takes in place of views.seatRig while it rides or drives a body of this kit: a program of the views section, framed about the ridden body. Its orbit is the one the seat's look steers, so it reaches an orbit op as the seat rig does. Absent keeps the seat rig.
   */
  camera?: string | null;
};

export type WorldMountBoard = {
  /**
   * Positive reach in world units at full scale.
   */
  radius: number;
  /**
   * Optional input edges for composing and releasing this route.
   */
  interaction?: WorldRouteInteraction | null;
  /**
   * Metric for measuring the route's reach.
   */
  distance?: WorldRouteDistance | null;
};

export type WorldMusicRow = {
  /**
   * The row's stable name — its mutation address.
   */
  name: string;
  /**
   * The authored document path or the embedded canonical score in a recipient projection.
   */
  source: string;
  /**
   * The SHA-256 hex64 of the referenced document's canonical bytes.
   */
  hash: string;
};

export type WorldNavigationArea = {
  /**
   * The area type, one of AreaTypes.
   */
  type: string;
  /**
   * A static placement whose Region is the area's volume, so one authored region both senses bodies and marks the ground under it.
   */
  placement?: string | null;
  /**
   * The area's own volume in world space: a sphere of Radius or a box of HalfExtents about Center, turned by YawDegrees.
   */
  region?: WorldPlacementRegion | null;
};

export type WorldNavigationConnectivity = "Axis" | "FacesAndEdges" | "Full";

export type WorldNavigationDomain = {
  /**
   * The stable domain name referenced by navigated producer targets.
   */
  name: string;
  /**
   * Whether cells follow ground, free 3D space, or a live medium.
   */
  kind: WorldNavigationKind;
  /**
   * The square cell width in world units.
   */
  cellSize: number;
  /**
   * The solid-clearance sphere radius. A medium domain also keeps this whole volume submerged.
   */
  agentRadius: number;
  /**
   * How close a body must come before advancing to the next waypoint.
   */
  arrivalDistance: number;
  /**
   * The hard A* expansion budget for one route search; zero for the domain's cell count, every cell in one route.
   */
  maxExpandedNodes: number;
  /**
   * The hard stored-waypoint budget for one route.
   */
  maxPathNodes: number;
  /**
   * The center of cell (0,0,0), relative to Parent when present and world-space otherwise; for a surface domain, resolved world Y is the ground-probe baseline. Absent beside a region.
   */
  origin?: [number, number, number];
  /**
   * The number of cells along the frame's X axis. Absent beside a region.
   */
  width?: number | null;
  /**
   * The number of cells along the frame's Z axis. Absent beside a region.
   */
  depth?: number | null;
  /**
   * A static placement whose box region is the domain's extent: its floor plan grown by Margin on every side gives the origin, width and depth, a surface probes its ground over the region's whole height (the baseline at its centre, the probe band its half height above and below), and a volume fills its height with layers. Its centre and half extents, less the margin, must fall on the cell grid.
   */
  region?: string | null;
  /**
   * How far a region-bound domain reaches past its region's floor plan on every side, in world units, so neighbouring districts share cells and a route crosses between them. Zero without a region.
   */
  margin?: number;
  /**
   * The number of cells along world Y; surface domains require one.
   */
  layers?: number;
  /**
   * The volume neighbour set; ignored by surface domains.
   */
  connectivity?: WorldNavigationConnectivity;
  /**
   * For a surface domain, the ground-search distance above origin Y.
   */
  probeUp?: number;
  /**
   * For a surface domain, the ground-search distance below origin Y.
   */
  probeDown?: number;
  /**
   * For a surface domain, the clearance capsule height.
   */
  agentHeight?: number;
  /**
   * For a surface domain, the greatest adjacent height delta.
   */
  maxStepHeight?: number;
  /**
   * For a surface domain, the greatest adjacent slope.
   */
  maxSlopeDegrees?: number;
  /**
   * For a medium domain, the named lattice field that cells must remain inside.
   */
  medium?: string | null;
  /**
   * Whether bodies navigating this domain follow shared goal fields: one field per goal over the domain's network, derived once and read a step at a time by every body heading there, in place of a route search per body. False keeps independent bounded A* searches, each within this domain.
   */
  shared?: boolean;
  /**
   * Optional static placement frame. Origin and grid axes are local to that frame; probes remain vertical. The frame must be undistributed and unit scale.
   */
  parent?: string | null;
  /**
   * The network the domain joins. Domains join where they share a cell only when their networks match, so a route or goal field crosses from one district's pavement to the next but never onto a road of another network. Absent joins the one unnamed network.
   */
  network?: string | null;
  /**
   * The area type of the domain's cells no area marks, one of AreaTypes; absent leaves them unmarked, costing one under every profile.
   */
  area?: string | null;
};

export type WorldNavigationKind = "Surface" | "Volume" | "Medium";

export type WorldNavigationProfile = {
  /**
   * The name a navigated target's profile selects.
   */
  name: string;
  /**
   * Each priced area type's multiplier, positive and at most MaxAreaCost; a type left out, and an unmarked cell, cost one.
   */
  costs?: {
    [k: string]: number;
  } | null;
  /**
   * The area types the agent never steps onto. A body already standing on one may step off it.
   */
  exclude?: (string | null)[] | null;
};

export type WorldNavigationSection = {
  /**
   * Finite rectangular domains, each compiled from the world's deterministic solid field, as authored; a region-bound domain's extent is read through Of.
   */
  domains?: (WorldNavigationDomain | null)[] | null;
  /**
   * The area type names the world's areas, domains and profiles use, in a stable order. The engine gives no type a meaning: a type costs what each profile says.
   */
  areaTypes?: (string | null)[] | null;
  /**
   * Marked volumes in precedence order: a cell takes the type of the last area holding the point a body standing on it stands at, else its domain's own Area.
   */
  areas?: (WorldNavigationArea | null)[] | null;
  /**
   * Named cost profiles a navigated producer target selects (Profile). A target with no profile pays one for every area.
   */
  profiles?: (WorldNavigationProfile | null)[] | null;
};

/**
 * One row of the nested-view table (render.nested): what a view shown inside another (through a window or portal, on a screen a camera films, or a session's screen) gives up while it is presented at or below a share of the display's height. A nested view takes the first row, in ascending Share, whose share it does not exceed, and gives up nothing past the last row; a world with no table gives up nothing at any size, so a portal that fills the screen is lit as the room behind it.
 */
export type WorldNestedViewQuality = {
  /**
   * The largest share of the display's height, in (0, 1], at which the row applies; rows ascend strictly.
   */
  share: number;
  /**
   * The finest shadow tier the view keeps: Off drops its cascades, so its lights take the probes' answer. Absent keeps the world's.
   */
  shadows?: ShadowTierNullable | null;
  /**
   * Whether the view keeps ambient occlusion: false drops it. Absent keeps the world's.
   */
  ambientOcclusion?: boolean | null;
  /**
   * How many of the viewed world's irradiance-volume levels the view reads, counted from the coarsest, at least one: that world traces, relights and publishes those alone, so a world seen through a small glass measures only its coarse light. Absent, or at least the volume's level count, reads every level.
   */
  indirectLevels?: number | null;
  /**
   * The render-scale ceiling the view renders at, in [0.125, 1] of its presented extent, below the presentation's own (the world's or device's renderScale), which every nested view keeps as its ceiling in any case. A nested view never reconstructs over time, so a reduced one is upscaled spatially. Absent keeps the presentation's.
   */
  renderScale?: number | null;
  /**
   * Minimum refresh rate for changing content at this share. Zero holds a seeded image. An absent rate updates on every presentation.
   */
  refreshHertz?: number | null;
};

export type WorldNestedViewQualityList = (WorldNestedViewQuality | null)[];

/**
 * Where a net parts and what opens it (Opening): an ellipse on the net's rest plane whose free nodes the authority drives out to its rim while By reads nonzero, so the ropes splay round a hole a body walks through at its full size, and back while it reads zero (Puck.Physics.FixedNet's opening). The centre is measured in metres, before the row's scale, from the facet's origin along its across edge and along its up edge made square to it; the net moves it to the middle of the grid cell holding it. Presentation plays Effect on the net's strands while it parts and again while it closes.
 */
export type WorldNetOpening = {
  /**
   * The cell that opens the net: a literal, or state.<row>[.<key>] naming a Fixed or Int cell; nonzero opens it.
   */
  by: BindableScalar;
  /**
   * The centre's distance along the across edge from the facet's origin, in metres before the row's scale; on the net.
   */
  centerAcross: number;
  /**
   * The centre's distance along the up edge from the facet's origin, in metres before the row's scale; on the net.
   */
  centerUp: number;
  /**
   * The ellipse's half axis along the across edge, in metres before the row's scale; positive.
   */
  halfWidth: number;
  /**
   * The ellipse's half axis along the up edge, in metres before the row's scale; positive.
   */
  halfHeight: number;
  /**
   * The seconds a closed net takes to open fully. Zero applies the change on the next tick.
   */
  openSeconds?: number;
  /**
   * The seconds an open net takes to close fully. Zero applies the change on the next tick.
   */
  closeSeconds?: number;
  /**
   * The form effect presentation sweeps over the net's strands, out from the opening's centre, as it parts and as it closes (a WorldFormEffect whose edge glows on both sides of its front and whose motes leave the strands it crosses), or null for none.
   */
  effect?: WorldFormEffect | null;
};

export type WorldObserverDisclosure = {
  /**
   * Which bodies an observer is delivered.
   */
  mode?: WorldObserverDisclosureMode;
  /**
   * The disclosure radius in metres for Radius; authored only for that mode.
   */
  radius?: number | null;
  /**
   * The minimum interval between remote projection snapshots. Zero requests every authority tick; the default is 0.03 seconds (30 Hz on the standard 240 Hz authority after whole-step quantization). Local in-process sinks are unaffected.
   */
  updateSeconds?: number;
};

export type WorldObserverDisclosureMode = "All" | "Radius" | "SelfOnly";

export type WorldObstructionLatch = {
  /**
   * World units a body must move from where the witness last (re)latched before it is considered to have genuinely moved on. Its squared comparison threshold must remain positive after Q48.16 compilation.
   */
  displacement?: number;
  /**
   * The raw MoveAdvance/MoveStrafe role-channel magnitude (each reads in [-1, 1]) below which the body counts as not actively driving.
   */
  idleThreshold?: number;
  /**
   * How long, in real time, an un-refreshed latch survives a solver pass reporting no push at all — absorbs ordinary query noise near a surface (a gradient/quantization boundary, or a body settled into a wall/ground corner under blended contact geometry). Must convert to a positive exact whole engine-tick count.
   */
  graceSeconds?: number;
};

/**
 * An opening's refraction and contact rings (screens[].source.ripple): idle interfering waves, expanding rings when a body touches or crosses the glass, an edge fade and a caustic highlight. Every member is optional and neutral (zero displacement, zero glow, unit contact strengths, exact collider contact) when omitted. Presentation only.
 */
export type WorldOpeningRipple = {
  /**
   * Metres of image displacement the idle waves add at most; zero leaves the glass still until touched.
   */
  idleAmplitude?: number;
  /**
   * Metres of image displacement a fresh contact's ring reaches; zero disables contact rings.
   */
  contactAmplitude?: number;
  /**
   * Metres per second a contact ring's front travels.
   */
  speed?: number;
  /**
   * Metres between a contact ring's crests.
   */
  ringLength?: number;
  /**
   * Seconds a contact's rings last.
   */
  lifetime?: number;
  /**
   * Share of the glass at each edge over which the refraction fades out, in [0, 0.5].
   */
  edge?: number;
  /**
   * Brightness of the caustic highlight riding the waves and rings.
   */
  glow?: number;
  /**
   * Linear RGB colour of the caustic highlight; absent is white [1, 1, 1].
   */
  glowColor?: DocumentVector3;
  /**
   * Strength of a contact made by touching the glass, in [0, 1]; absent is 1.
   */
  touchStrength?: number;
  /**
   * Strength of a contact made by passing through the glass, in [0, 1]; absent is 1.
   */
  crossStrength?: number;
  /**
   * Extra distance, in metres past a body's collider radius, within which the body touches the glass; absent is 0.
   */
  reach?: number;
};

export type WorldOwnership = {
  /**
   * The owned thing.
   */
  subject: OwnershipSubject;
  /**
   * Who owns it.
   */
  owner: OwnershipOwner;
};

export type WorldPadElement = "LeftStickX" | "LeftStickY" | "RightStickX" | "RightStickY" | "LeftTrigger" | "RightTrigger" | "South" | "East" | "West" | "North" | "DpadUp" | "DpadDown" | "DpadLeft" | "DpadRight" | "LeftShoulder" | "RightShoulder" | "Start" | "Back";

export type WorldPatch = {
  /**
   * The row's stable name — its mutation address; referenced by Synth and by PatchId facets.
   */
  name: string;
  /**
   * The referenced document's file path.
   */
  source: string;
  /**
   * The SHA-256 hex64 of the referenced document's canonical bytes.
   */
  hash: string;
};

export type WorldPatrolSample = {
  /**
   * Normalized horizontal coordinate, from the left.
   */
  x?: number;
  /**
   * Normalized vertical coordinate, from the top.
   */
  y?: number;
};

/**
 * One placement instance row — a creation asset stamped into the world by reference: transform + facets as data, addressed by its stable Id. A placement whose creation carries timeline frames is animated: it replays client-side on the render clock through the reserved dynamic-transform pool (distribution/mirror facets are static-stamp-only and reject on an animated row). A placement carrying an Inhabit facet is a live population body rather than furniture (see WorldPlacementInhabit); its declared creation eyes derive WorldCamera feeds and its declared faces derive screens (both at the delivery boundary, never written to the document).
 */
export type WorldPlacement = {
  /**
   * The row's stable string id (its mutation address). It may not carry : or be exactly $each (TryValidateId).
   */
  id: string;
  /**
   * The referenced Id (must resolve; removal of a referenced creation rejects loudly).
   */
  prototypeId: string;
  /**
   * The opaque stored translation — a local offset when Parent is null, or relative to Parent's composed frame otherwise (see Parent). A dealt child's is its displacement from its DealSlot's offset in its template's region (LocalFrame). Exact runtime writes retain Q48.16 through serialization; geometric readers require a resolved frame. Inert (still validated and stored, but read by nothing — neither the resolve nor the renderer) when Attach is set: the row's live position is the resolved attachment, never this authored one.
   */
  position: WorldPlacementTranslation;
  /**
   * The stamp yaw about +Y, degrees — world-space when Parent is null, added to the parent's own composed yaw otherwise. Same attach caveat as Position.
   */
  yawDegrees: number;
  /**
   * The uniform stamp scale in Parent's frame (clamped to the placement policy envelope by validation). A parent's scale multiplies it as it multiplies the row's offset, as an SVG group's does (LocalFrame), so the row's size in the world is its composed frame's FixedScale (its stamp's Frame): every consumer that sizes the row's drawn form, colliders, faces, net, region, board or anchored light reads that, never this local value. An attached or inhabited row has no static frame, so its own scale is its whole one.
   */
  scale: DocumentScalar;
  /**
   * The placement distribution, or null for a single copy. Static placements accept a Lattice or Noise region, each with a none fill — Lattice materializes a regular two-axis grid (PatternFor); Noise materializes a deterministic hash-sampled instance set instead (SampledFixedOffsetsFor), the placement twin of the field lattice's own Noise fill. Refused together with Attach.
   */
  distribution?: WorldDistribution | null;
  /**
   * The authored local reflection plane, or null for no reflected copy. Refused together with Attach.
   */
  mirror?: WorldPlacementMirror | null;
  /**
   * The placement's emission facet (a synth voice the stamp itself makes — see WorldEmission), or null for silent. Under Distribution the emission binds to the placement root only. Omitted from the wire when null. Composes with Attach: an attached row's source point rides the resolved live pose (Client.WorldAnchorPoses) instead of the row's static position, and an inactive carrier silences the emitter rather than leaving it at a stale point.
   */
  emission?: WorldEmission | null;
  /**
   * The placement's solidity facet (see WorldSolid). Both contact providers compile the creation's emitted shapes; analytic collision uses per-primitive colliders, including exact half-spaces for planes. Omitted from the wire when null. Composes with Attach under the analytic provider only (WorldColliderSet.RefreshAttached recomputes an attached row's colliders every tick from the resolved live pose); still refused together under the field provider, which compiles every solid row's geometry once into one SDF program and never rebuilds it per tick.
   */
  solid?: WorldSolid | null;
  /**
   * The inhabit facet (null = decoration), binding the row to live population bodies. Omitted from the wire when null. Refused together with Attach — a row cannot both spawn its own driven bodies and ride another body's pose.
   */
  inhabit?: WorldPlacementInhabit | null;
  /**
   * Per-instance overrides of the creation's declared faces (null = every face shows its declared default). Omitted from the wire when null. Orthogonal to Attach (a content selector, not a transform) — composes freely, like every other facet that now tracks the dynamic pose.
   */
  faceSources?: WorldPlacementFaceList | null;
  /**
   * The placement's region facet (see WorldPlacementRegion) — a named volume the world-events feed watches for body enter/exit, or null for none. Omitted from the wire when null. Composes with Attach: an attached row's sensing sphere centers on the resolved live pose (Server.WorldEventFeed.CollectRegions) instead of the row's static position — see WorldPlacementRegion's own remarks.
   */
  region?: WorldPlacementRegion | null;
  /**
   * The placement's attach facet (see WorldPlacementAttach) — binds the row's resolved world pose to a live population body, or null for a static/authored transform (the default, unchanged behavior). Omitted from the wire when null.
   */
  attach?: WorldPlacementAttach | null;
  /**
   * The placement's contribution facet (see WorldPlacementContribution) — marks the row a host-authored slot a federation partner fills, or null for an ordinary placement. Omitted from the wire when null. Composes with every other facet: the facet governs which creation the row shows and for how long, never its transform.
   */
  contribution?: WorldPlacementContribution | null;
  /**
   * The placement's response facet (see WorldPlacementResponse) — the ordered prototype swaps a lattice-field or state-cell condition fires, or null for an ordinary placement that always shows PrototypeId. Omitted from the wire when null. Refused together with Attach, Inhabit, and FaceSources.
   */
  respond?: WorldPlacementResponseList | null;
  /**
   * The placement's grip facet (see WorldPlacementGrip) — overrides the world's default hold policy for this row's compiled surface(s), or null to inherit the world default. Omitted from the wire when null. Requires Solid (validated).
   */
  grip?: WorldPlacementGrip | null;
  /**
   * The placement's board facet (see WorldPlacementBoard) — the tabletop primitive, or null for no anchored topology. Omitted from the wire when null.
   */
  board?: WorldPlacementBoard | null;
  /**
   * Another placement's Id this row's frame composes over, or null for a world-space row (today's behavior, unchanged). Position/YawDegrees become this row's own LOCAL offset/heading in the parent's composed frame: the parent's resolved yaw rotates the offset before adding the parent's resolved position (the same local-offset-rotated-by-orientation convention WorldPlacementAttach already uses), and yaw adds. Resolved by WorldPlacementFrameCompilation into PlacementFrames, with cached frames only for immutable inputs and fresh frames for state-bound translations or lattice steps, which every consumer of a placement's WORLD transform reads instead of this row's own Position/YawDegrees. Validated: must name a declared placement other than itself, must not close a cycle, and that placement must carry neither a Distribution nor a Mirror (an expanded row has no single frame to compose against). Parent scale multiplies the child's local offset and resolved scale.
   */
  parent?: string | null;
  /**
   * The placement's deal facet (see WorldPlacementDeal) — the row is a template whose instances are dealt from a keyed state row as child placements over its own Distribution region, or null for an ordinary placement. A template renders nothing and collides with nothing itself. Omitted from the wire when null. Requires Distribution; refused together with Inhabit, Attach, Respond, Mirror, and FaceSources.
   */
  deal?: WorldPlacementDeal | null;
  /**
   * A dealt child's reserved distribution slot, independent of its editable transform. Absent on ordinary placements and templates.
   */
  dealSlot?: number | null;
  /**
   * Named occupation, clearance, and influence volumes in this placement's local frame. The compiled static-query eligibility is exposed by Unsupported; ordinary inhabit/attach/distribution facets remain legal and are reported there when they have no single static frame.
   */
  spatial?: WorldPlacementSpatialVolumeList | null;
  /**
   * Which of Respond's entries held at the last response sweep, in authored order (WorldResponseHolding); empty while none holds, and always empty on a row without Respond. The response sweep writes it, and a booting document's state entries are settled into it before admission (SettleResponses); the row shows the lowest held entry, else its own authored PrototypeId (ShownPrototypeId). Refused on a row without Respond and with an entry at or past its entry count. A reader whose disclosure withholds a cell an entry reads is handed the holding without that entry (Disclosed). Omitted from the wire when empty.
   */
  holding?: WorldResponseHolding;
  /**
   * Optional one-time projection of each static occurrence onto explicitly named contact surfaces.
   */
  surface?: WorldPlacementSurface | null;
  /**
   * The placement's pointer surface (see WorldPointerSurface): a rectangle in the row's frame that a seat's pointer ray maps onto, with named regions a rule hit-tests, or null for none. Omitted from the wire when null.
   */
  pointer?: WorldPointerSurface | null;
  /**
   * The placement's turn facet (see WorldPlacementTurn): the row turns about its own up axis by an angle read from state, a turntable, or null for a row that keeps its authored yaw. Omitted from the wire when null.
   */
  turn?: WorldPlacementTurn | null;
  /**
   * The placement's net facet (see WorldPlacementNet): the row's creation is a net of rope strands the authority steps, that gives under the bodies leaning on it and carries the bodies holding it, or null for a rigid row. Omitted from the wire when null.
   */
  net?: WorldPlacementNet | null;
  /**
   * The placement's shift facet (see WorldPlacementShift): the row's root moves by an offset read from state, or null for a row that stays where it is placed. Omitted from the wire when null.
   */
  shift?: WorldPlacementShift | null;
  /**
   * The placement whose presentation includes this row, independent of its coordinates.
   */
  presentationFrame?: string | null;
  /**
   * The surface effect its descendants play through a change in their scale.
   */
  detailEffect?: WorldFormEffect | null;
  /**
   * On-demand procedural scatter configuration; streams visual copies and collision cells from seed.
   */
  scatter?: WorldPlacementScatter | null;
  /**
   * The placement's mount facet (see WorldPlacementMount): the row is a module attached to a socket of its Parent's creation by a socket of its own, and its pose is the one the mount derives (WorldSocketMount), or null for a row posed by its own transform. Omitted from the wire when null.
   */
  mount?: WorldPlacementMount | null;
  /**
   * The row's tilt about its own +X after its yaw, degrees; positive raises its -Z edge, as a body's pitch does. With RollDegrees it turns the row by Ry(yaw)·Rx(pitch)·Rz(roll) in its parent's frame (FromYawPitchRoll), so a card authored upright lies on a table at a pitch of -90. A tilted row, and every row under one, carries only the members whose readers compose the whole rotation (TiltedMembers). Zero, omitted from the wire, keeps the row level.
   */
  pitchDegrees?: number;
  /**
   * The row's tilt about its own +Z after its yaw and pitch, degrees. Zero, omitted from the wire, keeps the row level.
   */
  rollDegrees?: number;
  /**
   * The frames the row stands at, one an instance, or null for a row that stands once: an instanced row and every row whose id spells Token and reaches it through its Parent or Attach placement are one definition the document carries once and the world stands once an instance (WorldPlacementInstances). Every Token a member spells reads as the instance's ordinal, and instance k of the instanced row stands at the k-th frame in place of its own position, yaw and parent. A loaded document holds the instances only, so no reader past the load meets this member.
   */
  instances?: WorldPlacementInstanceList | null;
  /**
   * The ordinal of the instance this row stands for (WorldPlacementInstances), which every Token a prototype it shows spells reads as, so one prototype draws each instance's own state; null for a row that stands for none, whose prototypes spell no token.
   */
  instance?: number | null;
};

/**
 * A placement's attach facet — binds the row's stamp to a live population body's transform, so the resolved world pose follows that body every tick (an avatar's hat, held item, nameplate, or aura) instead of sitting at the row's own authored Position/YawDegrees. The offset rides the body's own local frame — rotated by the body's orientation before adding, the Puck.SdfVm.Views.OrientedFollowRig/FirstPersonRig convention for a moving anchor, never the world-axis FollowRig shape a fixed subject would use. The resolved pose is never written back into the document, and it is derived twice, at two clocks, from the one authored facet: the authoritative answer is fixed point — the body's fixed-point pose composed with this facet's authored (float, quantized at resolution like every other placement field) offset, by Puck.World.Server.WorldPlacementAttachment.TryResolve, on demand by world.attachments and once per tick by attached local gravity areas;the rendered pose is presentation float — the same composition over the client's interpolated body pose, packed every frame by Client.WorldCreationInstances, which is what makes an attached row visibly ride its body as smoothly as the body itself. An attached row draws through that reserved stamp pool and not as a static stamp (Client.WorldPlacementStamper.IsStaticStamp), and it charges the live creation instance storage like an animated row does. Region, solid (under the analytic contact provider), and emission were once refused on the same row as this one because each read the row's own static transform — all three now read the same resolved dynamic pose instead (Server.WorldEventFeed.CollectRegions, Server.WorldColliderSet.RefreshAttached, Server.WorldGravityField.RefreshAttachedAreas, Client.WorldAnchorPoses), so a region's aura, an analytic collider's hitbox, and an emission's voice all track the carrier: an equipped item's sensing sphere, hitbox, or source point rides the body it is attached to. What stays refused: distribution/mirror (static-stamp-only, the same rule an animated or inhabited row already enforces), inhabit (a row cannot both spawn its own driven bodies and ride another's), and solid specifically under the field contact provider (it compiles every solid row's geometry once into one SDF program and never rebuilds it per tick) — refused by name rather than defining a blend (see WorldDefinitionValidator).
 */
export type WorldPlacementAttach = {
  /**
   * The 0-based population entity index the placement rides — the same indexing Entity and the console's body:<n> grant subject use, not the 1-based player.* seat number (body:1 is "player 2"). Validated within 0..the world's authored population capacity; the target need not be active at author time (see remarks — an inactive body at runtime makes the row contribute nothing, it does not refuse). Absent when Placement names the carrier; a row authors exactly one of the three carrier spellings.
   */
  bodyIndex: number | null;
  /**
   * The stamp's position offset in the body's own local frame, world units.
   */
  localOffset: DocumentVector3;
  /**
   * The stamp's yaw offset from the body's own heading, degrees. Zero rides the body's exact facing.
   */
  localYawDegrees?: number;
  /**
   * The inhabited placement whose body the row rides, named by its Id: the lowest active entity that placement's inhabit facet spawned. The population assigns a body its index when it admits it, so a module that names its carrier this way rides it in whatever world composes the module and in whatever order. While no body inhabits the placement the row contributes nothing.
   */
  placement?: string | null;
  /**
   * The declared Int state.world row whose cell names the body the row rides: the cell holds a 0-based entity index, read as a rule's cell:<row>:<key> body reference reads one (BodyOfCell), so the row rides whichever body a rule writes there, follows it while the cell holds it, and contributes nothing once the cell clears (a negative number, or no cell). A pool of carried things (a stall's handhelds, a rack of torches) is one row per thing, each naming its holder's cell, so what the world stands follows the things it stocks rather than the bodies that could hold them.
   */
  state?: string | null;
  /**
   * The cell inside State, or null for its slot cell: present exactly when the row is keyed.
   */
  key?: string | null;
};

/**
 * A placement's board facet — the tabletop primitive. Anchors a state.lattices Grid topology (which already carries its own world-space origin/cellSize frame) to this placement, so a board and its topology share one placement — carriable as a unit once an attachment primitive picks it up. A topology is carried by at most one placement (validated). Occupancy is the only row the engine reads; Turn/Verdict/ Move/Plan are author-named convenience bindings world.tabletop echoes together — ordinary declared rows, never engine-interpreted, so this facet stays a reusable primitive and can be shared across board designs.
 */
export type WorldPlacementBoard = {
  /**
   * The state.lattices Grid topology this placement anchors.
   */
  topology: string;
  /**
   * The board-typed row over Topology holding current occupant codes.
   */
  occupancy: string;
  /**
   * An optional phase row read back beside the frame.
   */
  turn?: string | null;
  /**
   * An optional row read back beside the frame (a ruling on the last recorded change). Required when Enforcement is Return (validated).
   */
  verdict?: string | null;
  /**
   * An optional keyed row (conventionally cells "from"/"to") read back beside the frame. Required when Enforcement is Return (validated).
   */
  move?: string | null;
  /**
   * An optional board-typed row over Topology a future addon paints candidate cells into for highlight rendering — the seam, not the addon.
   */
  plan?: string | null;
  /**
   * What the engine itself does once Verdict refuses a move.
   */
  enforcement?: WorldBoardEnforcement;
  /**
   * The Verdict value the judge writes to accept a move — any other value is a refusal.
   */
  accept?: number;
  /**
   * How a seat sits down at the table, or null for a table no seat engages: the context button that engages and leaves it, how near a seat must stand and the board view its camera eases to.
   */
  engage?: WorldTabletopEngage | null;
  /**
   * The height above the topology's origin, in world units, of the plane a pointer ray meets when it picks a cell (board(pointer, …)): the playing surface, so a cell under the pointer is the cell the eye sees. Any player's ray picks on it, seated at the board or looking at it through a camera of its own. Non-negative.
   */
  surface?: number;
};

/**
 * A placement's contribution facet: the row is a slot whose frame (id, pose, scale, and these lifecycle terms) is host-authored and whose creation a federation partner supplies through ordinary mutations. Null is an ordinary placement.
 */
export type WorldPlacementContribution = {
  /**
   * The authored lifecycle.
   */
  tenure: WorldContributionTenure;
  /**
   * The host-owned Id the slot shows while unfilled and returns to on retraction. Must resolve to a declared creation row.
   */
  slotCreationId: string;
  /**
   * The authored adjacencies row name the presence check watches — the same key the $link:<adjacencyName> reserved rule channel reads. Required for Presence, refused beside Endowed.
   */
  link?: SafeName | null;
  /**
   * Seconds the watched link may stay unreachable before the piece retracts, compiled to simulation ticks through CompiledGrace at each sweep observation and stamped once into RetractDeadlineTick. Zero disables the grace (retract on the first observed outage); a rate-0 world compiles to Never, so nothing retracts. Refused beside Endowed unless zero.
   */
  graceSeconds?: number;
  /**
   * Server-stamped. The acting principal that filled the slot; null while unfilled. Never accepted from a submitted payload or an authored document.
   */
  contributor?: Principal | null;
  /**
   * Server-stamped. The simulation tick at or after which the presence sweep retracts this slot; null while the link is reachable.
   */
  retractDeadlineTick?: number | null;
};

/**
 * A placement's deal facet: the row is a template whose instances are dealt from a keyed state row, one child placement per cell, laid out over the template's own Distribution region in cell order. The template itself renders nothing and collides with nothing; its prototype, its Scale and its Solid/Grip/Region/ Emission facets are what every child is stamped with. The region's offsets are metres in the template's frame, never scaled by it. A child is an ordinary placement row named <template>/<cellKey> (ChildId) with Parent naming the template and DealSlot its slot. Its Position is its displacement from that slot, so its local frame is the slot's fixed-point offset (SlotOffset) plus that displacement, composed by WorldPlacementFrameCompilation, and moving a child to another slot moves it with its displacement. It is installed by the per-tick sweep (Server.WorldTick.SweepPlacementDeals) through the shared placement projection install, which refreshes colliders and delivery. The source cells journal, undo and replay; their derived children are reprojected without adding declaration edits to the journal.
 */
export type WorldPlacementDeal = {
  /**
   * The keyed state.world row whose cells are dealt, of any cell kind. One child per cell, keyed by the cell's key.
   */
  row: string;
  /**
   * The optional variant selection: a second keyed row read at the same key, whose cell text (an integer cell spelled as text) selects a prototype from Map; a cell with no entry, or no cell at all, deals the template's own prototype.
   */
  variants?: WorldPlacementDealVariants | null;
  /**
   * Which properties of existing instances are owned by gameplay. Absent synchronizes copied properties with the template. New instances receive the template's supported copied facets.
   */
  preserve?: WorldPlacementDealPreserve | null;
  /**
   * Optional bounded rearrangement policy. Requires instance-owned transforms and a footprint.
   */
  reflow?: WorldPlacementReflow | null;
  /**
   * Which slot a cell's child stands at: the lowest free one (Free, the default) or the one its key names (Key).
   */
  slots?: WorldDealSlots;
};

/**
 * Instance-owned properties which reconciliation seeds at creation and subsequently preserves. Membership and the allocated deal slot remain owned by the source row.
 */
export type WorldPlacementDealPreserve = {
  /**
   * Preserve an existing child's displacement from its slot, yaw, and scale.
   */
  transform?: boolean;
  /**
   * Preserve its prototype, including changes made by responses.
   */
  prototype?: boolean;
  /**
   * Preserve its other facets, including responses and face sources.
   */
  facets?: boolean;
};

/**
 * A deal facet's variant selection: a keyed row read at the dealt cell's key, and the map from that cell's text to the prototype the child is dealt with.
 */
export type WorldPlacementDealVariants = {
  /**
   * The keyed state.world row read at the dealt cell's key. May be the dealt row itself.
   */
  row: string;
  /**
   * Cell text (an integer cell's value spelled as text) to the Id the child shows. Every value must resolve to a declared, non-animated creation.
   */
  map: {
    [k: string]: string | null;
  };
};

/**
 * A per-instance override of one declared creation face's feed — the face twin of the emission facet's per-instance override channel.
 */
export type WorldPlacementFace = {
  /**
   * The declared Name to override.
   */
  face: string;
  /**
   * The screen source the face shows, in the existing WorldScreenSource vocabulary.
   */
  source: WorldScreenSource;
  /**
   * The face's portal facet (see WorldPlacementPortal) — absent (the default) means this face is not a door. Optional and trailing deliberately: a face authored before this facet existed round-trips unchanged, and it composes freely with Source — the door and the screen it shows are independent facts about the same face.
   */
  portal?: WorldPlacementPortal | null;
  /**
   * How the face's screen samples its source's image, as a screen row's Filter does: Nearest, the default, keeps each source pixel crisp; Linear blends between source pixels. Omitted from the wire when Nearest.
   */
  filter?: GpuSamplerFilter;
  /**
   * The id of the screen material the face's screen draws its picture through, as a screen row's Material does, or null for none. Refused on a window. Omitted from the wire when null.
   */
  material?: string | null;
  /**
   * The destinations the face's portal and session source lead to and show, chosen by a state cell (WorldFaceRoutes), or null for a face that always leads where its own portal and source say. Omitted from the wire when null.
   */
  routes?: WorldFaceRoutes | null;
};

export type WorldPlacementFaceList = (WorldPlacementFace | null)[];

/**
 * A placement's grip facet — overrides the world's DefaultHold hold policy for every collider this row compiles, composing as the tighter authoring layer: present, it decides; absent, the row's colliders fall back to the world default. Requires Solid (nothing else compiles a collider a grip trait could apply to). Every collider a distribution/mirror expands from one row shares the row's single grip decision — a lattice of holdable handholds is authored as one placement, not one per copy.
 */
export type WorldPlacementGrip = {
  /**
   * Whether a body's surface hold may take this row's compiled surface(s), overriding the world default.
   */
  holdable: boolean;
};

/**
 * A placement's inhabit facet — the row's binding to live population bodies. An inhabited placement is a normal entry in the entity table: it holds a Puck.World.Server.WorldBody, integrates under the named kit, and is addressable as Entity like any avatar. Its stamp rides the body's pose instead of the row's static transform; the row's position/yaw become its spawn pose. Absent (null) = decoration, the unchanged furniture behaviour.
 */
export type WorldPlacementInhabit = {
  /**
   * The Name the bodies move under, authored literally or through a Text state cell (state.<row>.<key>) every reader reads whole, which is read as each body is admitted (and as a structural install binds a standing body again), so a pool shared by several games stands each body under the kit its game names. Null resolves the creation's own Locomotion token AS a kit name — a creation declaring "swim" inhabits the world's kit row named "swim". Neither resolving is a loud rejection naming every kit the world declares; a write that leaves the cell naming no kit is refused where a written binding is judged, and a body is admitted only while the cell names a declared kit.
   */
  kit: DocumentIdentifier;
  /**
   * The Name the bodies wear, authored literally or through a Text state cell read as Kit's is, under the same rules; or null to wear an implicit creation look on this placement's own PrototypeId.
   */
  look: DocumentIdentifier;
  /**
   * The live, idle, or named producer source the bodies wake on.
   */
  source: IntentSource;
  /**
   * How many bodies: an authored literal, or a live cell reference naming an Int state.world row whose value the population admits and retires bodies to track (WorldPopulation.ReconcileInhabitCounts) — the spawner primitive a crawl's mob generator rides. Either way, bounded by the world's authored peer capacity; a cell reference is additionally bounded by Distribution's own sample count, the tighter of the two winning. Absent is an authored literal of 1 — see ResolvedCount.
   */
  count?: WorldPlacementInhabitCount;
  /**
   * The region and deterministic fill sequence that place the bodies relative to the placement root.
   */
  distribution?: WorldDistribution | null;
  /**
   * The name of the companion role (WorldRole) the body holds: it goes where the player it follows goes, under the role declaration of each world it enters. Absent: the body holds no role.
   */
  role?: string | null;
  /**
   * The 0-based local seat whose player the role's body follows. Required with Role and refused without it.
   */
  follows?: number | null;
  /**
   * A shared Int cell ({"row": "<row>"[, "key": "<key>"]}) that admits this facet's bodies: while it holds zero the facet stands no body whatever Count says, and while it holds any other value Count stands. Every placement naming one cell is a pool whose bodies stand and leave on one write of it (WorldPopulation.ReconcileInhabitCounts), however many there are. Absent: the count alone decides. Refused as a literal and beside Role.
   */
  pool?: WorldPlacementInhabitCount;
};

export type WorldPlacementInhabitCount = number | {
  [k: string]: unknown;
};

/**
 * One frame an instanced placement stands at (Instances): instance k of the row stands here in place of the row's own position, yaw and parent.
 */
export type WorldPlacementInstance = {
  /**
   * The instance's local offset, in its Parent's frame or the world's.
   */
  position: WorldPlacementTranslation;
  /**
   * The instance's yaw about +Y, degrees, added to its parent's.
   */
  yawDegrees?: number;
  /**
   * The placement the instance's frame composes over, or null for a world-space instance.
   */
  parent?: string | null;
};

export type WorldPlacementInstanceList = (WorldPlacementInstance | null)[];

/**
 * A reflection plane in a placement's local frame.
 */
export type WorldPlacementMirror = {
  /**
   * The plane normal.
   */
  normal: DocumentVector3;
  /**
   * The signed plane offset along the normalized Normal.
   */
  offset: number;
};

/**
 * A placement's mount facet: the row is a module attached to a socket of its parent's creation by a socket of its own (its plug), at one of the parent socket's cells and one of its turns. The row's pose is the mount's, derived in fixed point by TryDerive: a submission names the attachment and never a pose, and the validator refuses a mounted row whose stored pose is not its mount's.
 */
export type WorldPlacementMount = {
  /**
   * The parent creation's socket the row mounts on.
   */
  socket: string;
  /**
   * The row's own creation's socket that mates with it.
   */
  plug: string;
  /**
   * The socket's mounting point, three indices; null for the origin.
   */
  cell?: number[] | null;
  /**
   * Which of the socket's evenly spaced headings the row takes, from zero.
   */
  turn?: number;
};

/**
 * A placement's net facet: the row's creation is a net of rope strands that gives under the bodies that lean on it and carries the bodies that hold it (a climbing net, a rope bridge, a hammock, a cargo net, a banner, a sail). The authority keeps a coarse grid of nodes over the parallelogram Origin + s·Across + t·Up in the row's frame, steps it in fixed point every tick it is awake (Puck.Physics.FixedNet: its strands' caps, its pins, its reach), and lets it sleep when nothing touches it. The net collides as a sheet of thin boxes over its node cells, posed every tick, a body holding it rides it and loads it with its weight, and a body leaning on it pushes its nodes out; presentation draws the creation baked once at rest and displaces each vertex by the nodes' offsets about it, so a net that moves rebuilds no program and keys no mesh.
 */
export type WorldPlacementNet = {
  /**
   * The nodes along Across, 2 to MaxNodesPerEdge.
   */
  columns: number;
  /**
   * The nodes along Up, 2 to MaxNodesPerEdge.
   */
  rows: number;
  /**
   * The rest position of node (0, 0), in the row's frame.
   */
  origin: DocumentVector3;
  /**
   * The rest edge from node (0, 0) to the last column's, in the row's frame.
   */
  across: DocumentVector3;
  /**
   * The rest edge from node (0, 0) to the last row's, in the row's frame; not parallel to Across.
   */
  up: DocumentVector3;
  /**
   * Whether the first column, along Up at the origin, is held to the frame.
   */
  pinLeft?: boolean;
  /**
   * Whether the last column is held to the frame.
   */
  pinRight?: boolean;
  /**
   * Whether the first row, along Across at the origin, is held to the frame.
   */
  pinBottom?: boolean;
  /**
   * Whether the last row is held to the frame. At least one edge is held.
   */
  pinTop?: boolean;
  /**
   * The mass one free node carries, in kilograms; positive.
   */
  nodeMass?: number;
  /**
   * One strand's stiffness against stretch past its length, in newtons per metre; positive.
   */
  stiffness?: number;
  /**
   * The share of a node's speed lost each second; non-negative.
   */
  damping?: number;
  /**
   * The slack each strand carries past its rest spacing, as a share of it, in [−0.5, 1]: positive hangs the net loose, so it gives freely until its strands draw taut; negative strings it taut, each strand that share shorter than the spacing, so a load bellies it in proportion to its weight.
   */
  sag?: number;
  /**
   * The farthest a node moves from rest, in metres before the row's scale; positive.
   */
  reach?: number;
  /**
   * The slices a step is cut into, each solving every strand once, 1 to MaxSubsteps: more converge a stiffer net, at a strand solve each per strand.
   */
  substeps?: number;
  /**
   * The thickness the net collides at, in metres before the row's scale: each node cell is a box this thick about the nodes' surface, and a body leaning on the net pushes its nodes until they stand this far beyond the box's face; positive.
   */
  strand?: number;
  /**
   * The mass, in kilograms, a body of authored size loads the net with while it holds it, scaled by the cube of the body's size; non-negative.
   */
  bodyMass?: number;
  /**
   * The speed, in metres a second, under which every node counts as still; non-negative.
   */
  restSpeed?: number;
  /**
   * The seconds every node must stay still, untouched, before the net sleeps; non-negative.
   */
  sleepSeconds?: number;
  /**
   * World-space acceleration of free nodes in metres per second squared. Omission gives zero.
   */
  gravity?: DocumentVector3;
  /**
   * Where and how the net parts while a state cell says open (WorldNetOpening), or null for a net that never parts.
   */
  opening?: WorldNetOpening | null;
  /**
   * The net's local ticks per world tick, a scalar or state cell. Omission gives unit rate.
   */
  localTimeRate?: BindableScalar;
};

export type WorldPlacementPolicyDefaults = {
  /**
   * Boot-consumed. The extra screen indices the probe reserves, bounded only by the screen index's format (MaxScreenIdentities).
   */
  authoringHeadroomScreens: number;
  /**
   * Boot-consumed. The instances the probe reserves beyond the boot scene, so live editing grows into buffers already sized for it; clamped to what the engine's instance ceiling leaves above the boot scene. It is no quota: buffers grow past it, and only the engine ceiling refuses a candidate.
   */
  authoringHeadroomInstances: number;
  /**
   * Live-consumed. The placement uniform-scale envelope's floor — a pure validator bound, revalidated on every placement mutation.
   */
  minPlacementScale: number;
  /**
   * Live-consumed. The placement uniform-scale envelope's ceiling — also the worst-case scale Client.WorldCreationInstances's probe bound-radius reads (bound radius is spatial-cull metadata, never a word-capacity term, so re-reading it live every build cannot desync the frozen capacity floor).
   */
  maxPlacementScale: number;
  /**
   * Live-consumed. The proximity-candidate radius (world units) around a seat's editor focus point — cycling never walks the whole world (the explicit candidate policy).
   */
  candidateRadius: number;
  /**
   * Live-consumed. The candidate-count cap: at most this many nearest in-radius rows enter the cycle ring.
   */
  candidateCap: number;
  /**
   * Live-consumed. The drag preview channel's missing-response fallback: a released overlay with no definition delivery after this many produced frames drops honestly.
   */
  previewDeadlineFrames: number;
};

/**
 * A WorldPlacementFace's portal facet — the authored decision that a face is a door: which WorldDestination row it leads to, and under what travel scope. Absent (the default) means the face is not a door — nothing here fires anything by itself; turning the decision into a diegetic step-into trigger is WorldInstanceHost's job (its per-tick portal scan, ScanInstancePortals, then ResolveAndEnqueueCoalescedTransfers), never this facet's. Durability, scope, and process-local instance selection live on the named WorldDestination row this facet points at, not here — a facet composes one destination selection with a travel scope, never re-authors how that destination is minted. Extensible deliberately (an optional-member record, the same widen-without-moving-existing-members shape WorldLatticeMedium's own remarks describe): a future fact-gate field (an authored predicate a traveler must satisfy to pass) adds cleanly as a new trailing member.
 */
export type WorldPlacementPortal = {
  /**
   * The Name of the destinations row naming the selected destination. Must resolve to an existing row — an undeclared name refuses by name (see WorldDefinitionValidator). No boot-time file-existence check on the destination's own referenced document — resolving the document is a future consumer's job; resolving the name, against this document's own destinations section, is this facet's own. Two reserved names name no row: SelfDestination, the world the door stands in, and OriginDestination, the way each traveller came: the door it last came through, in the world it left (its origin, carried with the traveller across authorities), which it steps back out of, or, when that world no longer runs, the door it left its home world by. A traveller that carries no origin this host can return it to takes Fallback, or is refused by name when the door names none.
   */
  destination: string;
  /**
   * Who travels through (see WorldPortalTravel). Absent resolves against the world's own portals.portalDefaults.travel (see WorldPortalsSection), or Body when the world declares no portals section at all — see WorldDefinitionValidator's resolution order, echoed by world.portals. Omitted from the wire when null.
   */
  travel?: WorldPortalTravel | null;
  /**
   * Where a traveler lands at the destination (see WorldPortalArrival). Default Spawn — unauthored worlds and every facet authored before this member existed are unchanged. Optional and trailing (the same widen-without-moving-existing-members shape Travel itself already follows).
   */
  arrival?: WorldPortalArrival;
  /**
   * The destination document's border face this facet's frame maps onto under Mapped — "<placementId>/<face>", the placement id and declared face name whose own placement transform (position + yaw) is the arrival anchor. Required exactly when Arrival is Mapped (refused by name otherwise, in either direction — see WorldDefinitionValidator). No boot-time cross-document existence check: the named document is not resolved at boot (same reason Destination is not), so an absent placement/face refuses at transfer time instead, against the destination's own delivered definition (see WorldPortalCounterpart). Omitted from the wire when null.
   */
  counterpart?: string | null;
  /**
   * The maximum number of live bodies and outstanding reservations admitted through this border at once, or null to use the destination population's remaining capacity. A full border refuses the current attempt immediately; it never queues.
   */
  capacity?: number | null;
  /**
   * The state condition (StateCondition, the condition a placement's respond reads) under which the door is open, read each tick the authority scans its doors; null for a door always open. A closed door fires nothing: a body that walks into it meets the frame as though no door hung there, and a body standing in it when it closes stays on the side it is on.
   */
  open?: WorldPlacementResponseCondition | null;
  /**
   * Who may pass: a condition on a row keyed by body index, read at the traveller's own index (Admits); null admits every traveller the destination admits. A body the gate refuses walks through the frame without crossing. The destination's admission still judges every body the gate lets in.
   */
  gate?: WorldPortalGate | null;
  /**
   * What the door does with a traveller its destination refuses for good, or a routed door's destination that does not resolve (see WorldPortalRefusal). Default Pass: the traveller keeps the pose its own motion gave it, as a body the Gate refuses does.
   */
  onRefused?: WorldPortalRefusal;
  /**
   * Where an origin door (OriginDestination, on the face or one of its routes) leads a traveller whose origin it cannot return to: one that came by no door (it spawned here, or crossed a seam), or whose origin no longer runs. Its destination names a destinations row and its counterpart the face the traveller steps out of there; its colour is never read, since the door's window is the face's own. Absent, such a traveller is refused by name and the door does what OnRefused says: the engine never guesses a way back.
   */
  fallback?: WorldFaceRoute | null;
};

/**
 * Author-selected work and payment policy for rearranging a deal template's children.
 */
export type WorldPlacementReflow = {
  /**
   * Maximum preparation, candidate, and overlap work units in one preview; preparation includes a conservative charge for sorting offsets. Exhaustion refuses without edits.
   */
  candidateBudget?: number;
  /**
   * Nonnegative Int units charged for each changed placement, including a spatial seed edit.
   */
  costPerMove?: number;
  /**
   * An Int state row paying the price. Required for a nonzero price.
   */
  costRow?: string | null;
  /**
   * The payer cell; absent selects an unkeyed row's slot.
   */
  costKey?: string | null;
};

/**
 * A placement's region facet — a named volume row, not a trigger system: any placement may carry one, turning its stamp into a sensing volume the world-events feed watches for body enter/exit edges (see Server.WorldEventFeed and the observe region:<name> grant subject). The region's name is the carrying placement's Id — one identity, never a second string kept in sync by hand. The volume is a sphere of Radius or an oriented box of HalfExtents (exactly one is authored), so a room or a corridor is one region. Its center is Center in the placement's resolved frame and a box turns with the placement's resolved yaw plus its own YawDegrees; the placement's own Scale never sizes it, since a region's size is its own authored extent, never derived from the creation's visual bounds, but the scale of the frame the row stands in does (GroupScale), so a region under a scaled group shrinks and grows with everything else in it. Presentation-only in itself (drawing no geometry); sensing reads the fixed-point shape ShapeAt compiles from the placement's resolved frame — unless the row also carries Attach, in which case the frame is the resolved live body pose instead (Server.WorldEventFeed.CollectRegions, the same resolve world.attachments answers): the sensing volume follows the carrier, and an inactive carrier senses nobody rather than sensing at a stale point. A body is inside when its foot point lies within the closed volume, the test Contains owns.
 */
export type WorldPlacementRegion = {
  /**
   * The sensing sphere's radius in world units, or zero for a box. A sphere's radius must be finite and positive (validated).
   */
  radius?: number;
  /**
   * The sensing box's half-extents in world units along its own axes, or absent for a sphere. Each must be finite and positive (validated).
   */
  halfExtents?: [number, number, number];
  /**
   * The volume's center in the placement's frame, in the frame's units (yawed with it, and scaled by its group's scale, GroupScale).
   */
  center?: [number, number, number];
  /**
   * A box's yaw about +Y in degrees, added to the placement's resolved yaw. Ignored by a sphere.
   */
  yawDegrees?: number;
  /**
   * How many occupants the work sheet prices a rule's forEach: region(...) sweep at: the bodies the author expects the place to hold at once. Absent for the most bodies that fit the volume (RegionSweepCapacity). It prices and nothing else: the region senses and counts every body inside it, and a sweep binds every one.
   */
  capacity?: number | null;
};

/**
 * One entry of a placement's response trait: while When holds, the row draws and collides as PrototypeId instead of its authored PrototypeId — the bridge that lets a placement react to live simulation state (a burning tree shows a charred stump; a filled account swaps a granary's face). Absent Respond, the placement always shows its authored prototype.
 */
export type WorldPlacementResponse = {
  /**
   * The condition tested every sweep — a lattice-field read or a state-cell read.
   */
  when: WorldPlacementResponseConditionNonNullable;
  /**
   * The creation the placement shows/collides as while When holds and no earlier entry does. Must resolve to a declared creation row.
   */
  prototypeId: string;
};

/**
 * The closed union a response entry's When speaks. Both arms evaluate against the SAME per-tick document the rule frame folds a rule's writes into before this sweep runs (Server.WorldTick.SweepPlacementResponses runs after EvaluateWorldRules' own end-of-tick fold), so a cell a rule wrote this tick already reads through StateCondition on the same tick's sweep.
 */
export type WorldPlacementResponseCondition = WorldPlacementResponseConditionFieldCondition | WorldPlacementResponseConditionStateCondition | null;

/**
 * The original lattice-field condition, unchanged from before this union existed: the named field read at the placement's own coupled cell, compared against a literal or another row's slot cell.
 */
export type WorldPlacementResponseConditionFieldCondition = {
  $type?: "field";
  /**
   * The field read at the cell.
   */
  field: string;
  /**
   * The comparison.
   */
  comparison: ExpressionComparisonNonNullable;
  /**
   * The scalar compared against (literal or state-row reference) — the same WorldLatticeScalar grammar a fields.reactions Transform/Expose condition already uses.
   */
  value: WorldLatticeScalar | null;
};

/**
 * The closed union a response entry's When speaks. Both arms evaluate against the SAME per-tick document the rule frame folds a rule's writes into before this sweep runs (Server.WorldTick.SweepPlacementResponses runs after EvaluateWorldRules' own end-of-tick fold), so a cell a rule wrote this tick already reads through StateCondition on the same tick's sweep.
 */
export type WorldPlacementResponseConditionNonNullable = WorldPlacementResponseConditionFieldCondition | WorldPlacementResponseConditionStateCondition | null;

/**
 * A state-cell condition: compares State's cell (its slot cell when Key is absent, else the cell at Key) against Value, or — when ComparandState is authored instead — against another declared row's cell, read live at the same evaluation. Exactly one of Value and ComparandState may be present, the same one-comparand rule CompareState already enforces for a rule's own gate — this facet reuses that field convention rather than inventing a second reading of "compare a state cell." Independent of the placement's position, and of whether the document declares a fields section at all.
 */
export type WorldPlacementResponseConditionStateCondition = {
  $type?: "state";
  /**
   * The state row compared — any declared state.world row of a numeric kind (never Text).
   */
  state: string;
  /**
   * The comparison.
   */
  comparison: ExpressionComparisonNonNullable;
  /**
   * The literal comparand, or null when ComparandState spells the comparand instead.
   */
  value?: number | null;
  /**
   * The cell inside State, or null for its slot cell. Refused when State is keyed and this is absent, or unkeyed and this is present.
   */
  key?: string | null;
  /**
   * Another declared state.world row, read live and compared instead of Value. Must share State's cell kind (refused by name otherwise).
   */
  comparandState?: string | null;
  /**
   * The cell inside ComparandState, on the same terms as Key. Refused when ComparandState is absent.
   */
  comparandKey?: string | null;
};

/**
 * A state-cell condition: compares State's cell (its slot cell when Key is absent, else the cell at Key) against Value, or — when ComparandState is authored instead — against another declared row's cell, read live at the same evaluation. Exactly one of Value and ComparandState may be present, the same one-comparand rule CompareState already enforces for a rule's own gate — this facet reuses that field convention rather than inventing a second reading of "compare a state cell." Independent of the placement's position, and of whether the document declares a fields section at all.
 */
export type WorldPlacementResponseConditionStateConditionNullable = {
  /**
   * The state row compared — any declared state.world row of a numeric kind (never Text).
   */
  state: string;
  /**
   * The comparison.
   */
  comparison: ExpressionComparisonNonNullable;
  /**
   * The literal comparand, or null when ComparandState spells the comparand instead.
   */
  value?: number | null;
  /**
   * The cell inside State, or null for its slot cell. Refused when State is keyed and this is absent, or unkeyed and this is present.
   */
  key?: string | null;
  /**
   * Another declared state.world row, read live and compared instead of Value. Must share State's cell kind (refused by name otherwise).
   */
  comparandState?: string | null;
  /**
   * The cell inside ComparandState, on the same terms as Key. Refused when ComparandState is absent.
   */
  comparandKey?: string | null;
};

export type WorldPlacementResponseList = (WorldPlacementResponse | null)[];

/**
 * Configures deterministic on-demand procedural scatter per spatial cell, streaming visuals and physics from a seed without materializing placement rows at boot.
 */
export type WorldPlacementScatter = {
  /**
   * Minimum center-to-center spacing at density 1.0, in metres.
   */
  minSpacing: number;
  /**
   * Sampling geometry (Planar, Volumetric, or Radial).
   */
  domain?: WorldScatterDomainKind;
  /**
   * Spatial bounds in placement-local coordinates for Planar and Volumetric domains.
   */
  bounds?: WorldScatterBounds | null;
  /**
   * Sphere radius in metres for the Radial domain.
   */
  radius?: number | null;
  /**
   * Optional minimum altitude offset above/below Radius for Radial.
   */
  altitudeMin?: number | null;
  /**
   * Optional maximum altitude offset above/below Radius for Radial.
   */
  altitudeMax?: number | null;
  /**
   * Streaming and collision partition edge length in metres (must not change instance IDs or positions).
   */
  cellSize?: number;
  /**
   * Scatter seed folded with the world seed and placement id.
   */
  seed?: number;
  /**
   * Optional authored spatial program computing density, scale, yaw, tilt, variant, material offset, and local offset.
   */
  program?: SdfSpatialDefinition | null;
  /**
   * Optional prototype variants chosen deterministically per point; defaults to the placement's primary prototype.
   */
  variants?: (WorldScatterPrototypeVariant | null)[] | null;
  /**
   * Distance, in metres, from any active view within which cells stream in on a presentation, for a placement with no thinning band; null takes DefaultStreamRadius. A placement with a band streams to ThinTo instead and authors none (StreamReach).
   */
  streamRadius?: number | null;
  /**
   * Optional distance in metres where progressive-rank distance thinning begins.
   */
  thinFrom?: number | null;
  /**
   * Optional distance in metres where density reaches zero (requires ThinFrom), which is also how far the placement streams. A solid placement has no band: what collides is drawn.
   */
  thinTo?: number | null;
  /**
   * The share of each copy's thinning margin, in [0, 1], over which a view shrinks it to nothing before its rank drops it (SdfMeshThin); null keeps each copy at its size until it is dropped. Requires a band.
   */
  thinShrink?: number | null;
  /**
   * Blend factor in [0, 1] aligning copy up axis with surface normal.
   */
  alignToSurface?: number;
  /**
   * The seeded yaw range, in degrees [0, 360], an instance turns through when the program writes no yaw; zero turns none.
   */
  randomYaw?: number;
  /**
   * Maximum deterministic tilt from normal/up in degrees [0, 90].
   */
  maxTiltDegrees?: number;
  /**
   * Tap step in metres used when sampling CPU surface mean curvature.
   */
  curvatureStep?: number | null;
  /**
   * Optional keyed Int state row name storing sparse per-instance overrides (-1 harvested/removed, > 0 variant override).
   */
  stateTable?: string | null;
  /**
   * Hard ceiling on admitted instances per cell.
   */
  maxPerCell?: number;
};

/**
 * A placement's shift facet: the row's root moves by an offset read from state, in world axes, added to wherever the row stands (its resolved frame, or the body it rides): a thing a rule places (a field cast where its caster stood) or moves (a floor button sinking under a foot and rising back). Each member is a literal or a numeric state binding, never keys, so the authority reads the offset exactly from the arena at a tick and a presentation reads the cells its mirror presents, interpolated between ticks. Absent (null) members are zero.
 */
export type WorldPlacementShift = {
  /**
   * The offset along world X, in metres.
   */
  x?: BindableScalar;
  /**
   * The offset along world Y, in metres.
   */
  y?: BindableScalar;
  /**
   * The offset along world Z, in metres.
   */
  z?: BindableScalar;
};

/**
 * The contract a named placement-local spatial volume contributes to queries.
 */
export type WorldPlacementSpatialRole = "Occupation" | "Clearance" | "Influence";

/**
 * A named spatial volume authored on one placement. The name is placement-local metadata; an influence channel is opaque to the engine and is never interpreted as water, power, or another game noun.
 */
export type WorldPlacementSpatialVolume = {
  /**
   * The stable name returned by spatial queries.
   */
  name: string;
  /**
   * Whether the volume occupies, reserves clearance, or reports influence.
   */
  role: WorldPlacementSpatialRole;
  /**
   * The common bounded shape.
   */
  shape: WorldSpatialShape;
  /**
   * An author-defined influence label. Required only for influence volumes.
   */
  channel?: string | null;
  /**
   * Whether layout policy must preserve this volume's placement transform.
   */
  pinned?: boolean;
  /**
   * Whether bodies inside this volume travel with its placement frame.
   */
  carriesBodies?: boolean;
};

export type WorldPlacementSpatialVolumeList = (WorldPlacementSpatialVolume | null)[];

/**
 * One-time directed projection of static occurrence roots onto named static contact geometry. The occurrence keeps its authored rotation and scale; its resolved origin is shared by presentation and collision.
 */
export type WorldPlacementSurface = {
  /**
   * Placement IDs whose static contact fields may receive a root. Surface and parent dependencies must be acyclic.
   */
  targets: (string | null)[];
  /**
   * World-space offset from each candidate root to the ray origin.
   */
  fromOffset: DocumentVector3;
  /**
   * World-space ray direction, normalized in fixed point.
   */
  direction: DocumentVector3;
  /**
   * Maximum ray length in world units.
   */
  reach: number;
  /**
   * Signed world-space displacement along the hit normal (negative embeds a root).
   */
  offset?: number;
  /**
   * Minimum cosine of hit normal with the opposite cast direction, in [0,1].
   */
  minFacing?: number;
  /**
   * Refuse derivation instead of dropping an occurrence when no proven eligible surface is found.
   */
  requireHit?: boolean;
};

/**
 * An opaque stored placement translation: a dealt child's displacement from its slot, otherwise an authored local offset. Geometry reads a resolved frame through WorldPlacementFrameCompilation, never this value as a position. Fixed-point writes and their JSON round trips retain every Q48.16 bit.
 */
export type WorldPlacementTranslation = [number, number, number] | string;

/**
 * A placement's turn facet: the row turns about its own up axis, through its origin, by phase + rate × clock turns added to its YawDegrees, a turntable driven from state. Each member is a literal or a numeric state binding, never keys, so the authority evaluates the angle exactly from the arena at a tick and a presentation reads the same formula over the cells its mirror presents. Nothing is integrated or stored: the angle is a function of the three values at the moment asked, so a clock row that advances on its own (a slot carrying advance(perSecond:)) turns the row continuously without a rule firing, a rate of zero holds it at its phase, and a rule that changes the rate keeps the angle continuous by rebasing the phase in the same write (phase += (rate − newRate) × clock). Absent (null) is a row that keeps its authored yaw.
 */
export type WorldPlacementTurn = {
  /**
   * The clock the rate multiplies, in the clock's own unit; usually a state binding to a slot that advances.
   */
  clock: BindableScalar;
  /**
   * The turns per clock unit; positive turns the row the way a growing YawDegrees does. Absent is one turn per unit.
   */
  rate?: BindableScalar;
  /**
   * The turns added before the rate's share. Absent is zero.
   */
  phase?: BindableScalar;
};

export type WorldPlacementsSection = {
  /**
   * The placements, in order.
   */
  rows?: (WorldPlacement | null)[] | null;
  /**
   * The live-placement policy — ABSENT derives from Rows (DeriveFrom: no live authoring, the scale envelope the rows span).
   */
  policy?: WorldPlacementPolicyDefaults | null;
};

export type WorldPlayerDefaults = {
  identities?: (WorldIdentitySeed | null)[] | null;
  neutralColor?: string | null;
  colorSequence?: WorldSequenceNullable | null;
  saturation?: number;
  value?: number;
  colorSearchLimit?: number;
  noseFactor?: number;
  pickerThreshold?: number;
  pickerNeutralColor?: string | null;
  pickerNeutralBlend?: number;
  seatCameraFeel?: WorldSeatCameraFeel | null;
  identityTemplate?: string | null;
  avatars?: (WorldAvatarExport | null)[] | null;
  admit?: WorldAvatarAdmission | null;
  deviceSeating?: WorldDeviceSeating;
  leftStick?: WorldStickResponse | null;
  rightStick?: WorldStickResponse | null;
  consoleToggle?: string | null;
  controllerColors?: (string | null)[] | null;
};

/**
 * One named rectangle of a pointer surface (Regions) or of a Simulation screen's face (Regions), in the source-normalized coordinates a pointer hit reads: x right and y down, each in [0, 1] across the face. A region with Rows is a list: a row read answers which of its equal rows, counted from the top, the hit lies in.
 */
export type WorldPointerRegion = {
  /**
   * The region's id, unique on its surface; a rule names the region by it.
   */
  id: string;
  /**
   * The rectangle's left edge, a fraction of the face's width.
   */
  left: number;
  /**
   * The rectangle's top edge, a fraction of the face's height.
   */
  top: number;
  /**
   * The rectangle's right edge; greater than Left.
   */
  right: number;
  /**
   * The rectangle's bottom edge; greater than Top.
   */
  bottom: number;
  /**
   * The number of equal rows the region divides into from top to bottom, or null for one. Omitted from the wire when null.
   */
  rows?: number | null;
};

/**
 * A pointer surface: a rectangle in a placement's frame that a seat's pointer ray maps onto, the way a Simulation screen's face maps one, so a creation's face (a console's glass, a panel of buttons) answers a pointer in fixed point from document data alone. The rectangle rides the row's resolved frame: its Origin, Right and Up are authored in the placement's own frame, turned by its yaw, and its lengths scale with its scale, so a surface authored in a creation's units lies on that creation's face wherever the row stands. A hit is the source-normalized point the ray meets, x right and y down, each in [0, 1) on the surface, and it is hit-tested against the surface's named Regions. A rule reads the pointer through pointer(<seat>|any, <placement>, <facet>) (PointerPrefix): x, y, on, press and a channel, region and a region's id, or row and a region's id. A participant points at a surface while it holds Control over the placement. Presentation draws nothing for a surface; the creation the row shows is what a player sees there.
 */
export type WorldPointerSurface = {
  /**
   * The rectangle's centre in the placement's frame, in the frame's units.
   */
  origin: DocumentVector3;
  /**
   * The unit axis, in the placement's frame, that x increases along.
   */
  right: DocumentVector3;
  /**
   * The unit axis, in the placement's frame, that y decreases along; orthogonal to Right. The surface faces along their cross product.
   */
  up: DocumentVector3;
  /**
   * The rectangle's half-width along Right, in the frame's units; positive.
   */
  halfWidth: number;
  /**
   * The rectangle's half-height along Up, in the frame's units; positive.
   */
  halfHeight: number;
  /**
   * The named rectangles of the surface a rule hit-tests, or null for none. Omitted from the wire when null.
   */
  regions?: (WorldPointerRegion | null)[] | null;
};

export type WorldPoolBodyBinding = {
  member: CellName;
  placement?: string | null;
  seat?: number | null;
};

export type WorldPoolBodyCarrier = {
  pool: CellName;
  field: CellName;
  /**
   * Gets the immutable mapping, with exactly one entry for each enum member.
   */
  bindings: (WorldPoolBodyBinding | null)[];
};

/**
 * The three independently authored sequences that seed a body's producer state.
 */
export type WorldPopulationVariation = {
  /**
   * The angular phase sequence.
   */
  phase: WorldSequence;
  /**
   * The scalar weave-frequency variation sequence.
   */
  weave: WorldSequence;
  /**
   * The paired activity-rate and altitude variation sequence.
   */
  activity: WorldSequence;
};

/**
 * Where a traveler lands at a WorldPlacementPortal's destination — the positional-continuity decision a portal facet authors on top of which destination it names.
 */
export type WorldPortalArrival = "spawn" | "mapped";

export type WorldPortalDefaults = {
  /**
   * The default travel scope (see WorldPortalTravel).
   */
  travel: WorldPortalTravel;
  /**
   * How long a destination reservation is binding, converted from source simulation ticks through the exact 50400 engine-tick bridge.
   */
  holdSeconds?: number;
  /**
   * Whether a crossing a full border refused tries again (see WorldTransferFullPolicy). Default Refuse: the first full refusal is final.
   */
  full?: WorldTransferFullPolicy;
  /**
   * Whether a party transfer reserves and commits as one cohort. When false, each member is a separate atomic body transfer.
   */
  partyAllOrNothing?: boolean;
  /**
   * How many more times a crossing a full border refused asks again under Retry, one source tick apart, before the refusal is final; 1 to MaxFullRetries under Retry, and 0 (the default) under Refuse.
   */
  fullRetries?: number;
};

/**
 * A door's gate (Gate): a row keyed by body index whose cell at a traveller's index decides whether that traveller passes. The author's rules write the row: a door bound to its opener writes the opener's cell, a party door writes each member's, so who may pass is a rule of play, never an engine choice.
 */
export type WorldPortalGate = {
  /**
   * The keyed numeric row read, one cell per body index (key "0", "1", …).
   */
  state: string;
  /**
   * The comparison the traveller's cell must satisfy.
   */
  comparison: ExpressionComparisonNonNullable;
  /**
   * The literal the cell is compared against; a cell the row does not hold reads as no value and refuses.
   */
  value: number;
};

/**
 * What a door (OnRefused) does with a traveller whose crossing its destination refused for good: a full border past its retries, an admission that denies the traveller, a destination that could not start, or a routed door's destination that does not resolve.
 */
export type WorldPortalRefusal = "Pass" | "Mirror";

export type WorldPortalTravel = "party" | "body";

export type WorldPortalsSection = {
  /**
   * The travel default every portal facet in this document falls back to when it authors no Travel of its own.
   */
  portalDefaults: WorldPortalDefaults;
};

/**
 * The named composition channel's own live read is at or above its declared threshold. Legitimate only inside a kit's shaping-row gate, where the world's channel table resolves Channel to an ordinal at kit-compile time.
 */
export type WorldPredicateHeld = {
  $type?: "held";
  /**
   * The declared composition channel name.
   */
  channel: string;
};

/**
 * The fact holds this tick.
 */
export type WorldPredicateNow = {
  $type?: "now";
  /**
   * The body fact.
   */
  fact: ActionFact;
};

/**
 * The fact held within the last WindowSeconds — a per-instance recency clock, refreshed while the fact holds and decaying otherwise (coyote time is Recently(Grounded, w)).
 */
export type WorldPredicateRecently = {
  $type?: "recently";
  /**
   * The body fact.
   */
  fact: ActionFact;
  /**
   * The recency window.
   */
  windowSeconds: number;
};

/**
 * Whether a named timer slot has drained.
 */
export type WorldPredicateTimerElapsed = {
  $type?: "timerElapsed";
  /**
   * The timer slot.
   */
  state: string;
};

export type WorldProbe = {
  /**
   * The probe's own name — SafeName-shaped, unique among the rows; probe.status and probe.record address it.
   */
  id: string;
  /**
   * The registered probe kind id (a puck.probe.manifest.v1 manifest's file stem) — checked against the shipped vocabulary at document load (IsRegisteredProbeKind), never interpreted here. The document never states where the kind runs; the kind's own registration decides kernel-on-device versus out-of-process model.
   */
  kind: string;
  /**
   * The probe's cadence ceiling, 1..240 Hz — a rate its host may run slower than (latest-wins throughout the pipeline), never faster.
   */
  rateHz: number;
  /**
   * The kind's sockets, by name, each bound to the frame source that fills it — the live-hardware leg. The socket vocabulary itself lives behind the kind's manifest, unchecked here; the host checks a bound name against it by name at boot, the same shallow-then-deep split every kind-vocabulary field follows. Mutually exclusive with Track. Omitted from the wire when null.
   */
  inputs?: {
    [k: string]: WorldFrameSource | null;
  } | null;
  /**
   * A recorded puck.probe.track.v1 document path, resolved against the world document's own directory, played back in place of every socket at once — probe.record's own output shape, the hardware-free leg every probe admits. Mutually exclusive with Inputs. Omitted from the wire when null.
   */
  track?: string | null;
  /**
   * The kind's config values, or null when the kind declares none or every field has a default. Not validated at document load — the kind's own manifest config schema validates it at boot, matching Config's shallow-then-deep precedent.
   */
  config?: unknown;
  /**
   * What this probe's channels drive, or null for a probe that is only read back.
   */
  bindings?: (WorldProbeBinding | null)[] | null;
};

export type WorldProbeBinding = WorldProbeBindingAxis | WorldProbeBindingParameter | WorldProbeBindingControl | null;

export type WorldProbeBindingAxis = {
  $type?: "axis";
  /**
   * The probe channel name — checked against the kind's manifest at boot, never here.
   */
  channel: string;
  /**
   * The axis' own name — kebab-case, 1..64 characters, unique among every probe's axis bindings. Publishes the input source id probe.<Source> (Puck.Input.InputSources.Probe.Axis), an ordinary bindable Axis1D source any binding overlay may map like a stick.
   */
  source: string;
  /**
   * The deadband about the channel's neutral, in [0, 1) of the mapped [-1, 1] axis range.
   */
  deadband?: number;
  /**
   * The hysteresis band width, in [0, 1), applied at the deadband edge.
   */
  hysteresis?: number;
  /**
   * The fixed-point EMA smoothing factor, in [0, 1] — 0 disables smoothing.
   */
  smoothing?: number;
  /**
   * The output quantization width, 1..16 bits.
   */
  quantizeBits?: number;
  /**
   * How long a reading stays live before the axis returns to neutral and confidence to zero. Must be finite and positive.
   */
  maxAgeSeconds?: number;
  /**
   * The 1-based local seat this axis is captured for. Forbidden (refused at load) on a seat-relative probe — a row instanced once per occupied seat because at least one of its camera sockets carries no seat of its own — whose axis bindings always take their own instance's seat; required (defaulting to seat 1) on a single-instance probe, exactly as before. null is the wire default. Omitted from the wire when null.
   */
  seat?: number | null;
};

export type WorldProbeBindingControl = {
  $type?: "control";
  /**
   * The probe channel name — checked against the kind's manifest at boot, never here.
   */
  channel: string;
  /**
   * The WorldCameraControls member this binding writes — one of pan, tilt, zoom, exposure, focus, brightness, contrast, saturation, sharpness, gain, whiteBalance, backlightCompensation, or fieldOfView.
   */
  control: string;
  /**
   * The control value a channel's mapped -1 resolves to.
   */
  minimum: number;
  /**
   * The control value a channel's mapped 1 resolves to. Must exceed Minimum.
   */
  maximum: number;
  /**
   * How long a reading stays live before this binding stops writing. Must be finite and positive.
   */
  maxAgeSeconds?: number;
};

export type WorldProbeBindingParameter = {
  $type?: "parameter";
  /**
   * The probe channel name — checked against the kind's manifest at boot, never here.
   */
  channel: string;
  /**
   * The presentation destination.
   */
  target: WorldProbeParameterTarget;
  /**
   * The [min, max] presentation range a channel's mapped [-1, 1] axis value lerps across. Must be finite with X < Y.
   */
  range: DocumentVector2;
  /**
   * How long a reading stays live before this binding stops writing. Must be finite and positive.
   */
  maxAgeSeconds?: number;
};

export type WorldProbeParameterTarget = WorldProbeParameterTargetPost | WorldProbeParameterTargetProbe | null;

export type WorldProbeParameterTargetPost = {
  $type?: "post";
  /**
   * The views.post[].name this targets — must name a row of this document.
   */
  pass: string;
  /**
   * The pass's package config field name — checked against the package's schema at boot, never here (the same shallow-then-deep precedent every kind-vocabulary field follows).
   */
  field: string;
};

export type WorldProbeParameterTargetProbe = {
  $type?: "probe";
  /**
   * The probes[].id this targets — a row of this document other than the binding's own.
   */
  id: string;
  /**
   * That probe's kind config field name — checked against its manifest at boot, never here.
   */
  field: string;
};

export type WorldPropertyRegistrySection = {
  /**
   * The declared property vocabulary — unique, non-empty, each naming a declared keyed int state row of the same name.
   */
  names: (string | null)[];
  /**
   * Gets the immutable dynamic pool-to-body bindings.
   */
  carriers?: (WorldPoolBodyCarrier | null)[] | null;
};

export type WorldPrototype = {
  /**
   * The row's stable string id — its mutation address and the handle placements reference — authored literally or through a Text state cell.
   */
  id: DocumentIdentifier;
  /**
   * The SHA-256 hex64 of the document's canonical bytes (Hash on the canonical result the compose boundary produces). ABSENT resolves to the hash computed from Document at load — an author never writes a content hash by hand; see Hash.
   */
  hash?: string | null;
  /**
   * Opaque triangles every static placement of the prototype draws beside its field, or null for none.
   */
  mesh?: WorldPrototypeMesh | null;
  /**
   * The lights the creation carries (WorldCreationLights): point, spot, tube and occluder lights that name no anchor, each positioned and aimed in the frame a placement draws the creation's shapes in (the placement's own frame, at its scale). Every placement showing the prototype carries them, so placing the creation places its light, moving the placement moves it, and a placement whose response shows another prototype shows that prototype's lights instead. A light of a placement that stands still (no attach, inhabit, turn or deal) is traced and occluded by the irradiance volume as an unanchored light is. null carries none.
   */
  lights?: (WorldRenderLight | null)[] | null;
  /**
   * How the creation darkens what stands about it (WorldPrototypeOcclusion): an analytic sphere, capsule or box fitted to its shapes that takes its share of the ambient and indirect light of the surfaces about it and casts a soft shadow toward every ranged light, screen and emitter face, wherever a placement or a body wearing it as a look stands. null, the engine default, casts none.
   */
  occlusion?: WorldPrototypeOcclusion | null;
  /**
   * Whether a placed copy reads its material layers in its own coordinates.
   */
  localMaterials?: boolean;
  /**
   * The named frames other creations mount on and by (WorldSocket), or null for none: what makes the creation a building module or a grid.
   */
  sockets?: (WorldSocket | null)[] | null;
  /**
   * Whether and how the creation is cut into and filled in play (WorldPrototypeDig), or null, the default, for a creation that takes no stroke.
   */
  dig?: WorldPrototypeDig | null;
  /**
   * The prototype this row is an attachment of, or null, the default, for a creation of its own. An attachment's document rides its base's shapes: its shapes may parent to the base's by name and name the base's drivers, and it changes the base's palette slots only through PaletteAttach (CreationAttachments). It is validated composed onto its base, never placed or worn on its own, and worn only through a look's attachment choice (Attachments). Its Hash is its own document's, so one attachment shares its identity across every composition that carries it.
   */
  attachesTo?: string | null;
  /**
   * Gets the creation document as it arrived: normalized when a mutation upserted it (the compose boundary canonicalizes), the author's own bytes when the world loaded it. Consumers read EngineDocument and Rig, which are normalized whichever way the row arrived.
   */
  document: CreationDocument | null;
};

export type WorldPrototypeDig = {
  /**
   * The lattice a stroke's centre stands on, in creation units.
   */
  quantum: number;
  /**
   * The box every stroke stays inside, brush and all, in the creation's frame.
   */
  bounds: WorldDigBounds;
  /**
   * The brushes a stroke may take, by index.
   */
  brushes: (WorldDigBrush | null)[];
  /**
   * The palette slot a cut's faces and a fill show.
   */
  material: number;
  /**
   * The most strokes the creation holds; a stroke past it is refused.
   */
  strokes: number;
  /**
   * Whether the authority refuses material a stroke would close onto a body (a fill, or the undo of a cut).
   */
  clear?: boolean;
};

export type WorldPrototypeMesh = {
  /**
   * The vertex positions, in the creation's frame.
   */
  vertices: [number, number, number][];
  /**
   * Three vertex indices per triangle.
   */
  indices: number[];
  /**
   * The index of the creation palette entry the triangles shade with.
   */
  material?: number;
};

export type WorldPrototypeOcclusion = {
  /**
   * The share, in [0, 1], of the ambient and indirect light the occluder takes away where it covers a surface's whole hemisphere; one by default.
   */
  strength?: number | null;
  /**
   * The share, in [0, 1], of a ranged light, screen or emitter face its shadow takes away where it covers the light whole; Strength by default.
   */
  shadow?: number | null;
  /**
   * How far past the occluder's bounding sphere, in the creation's units, it still darkens the ambient and indirect light, eased to nothing there; the bounding sphere's own radius by default. It bounds only that darkening: the shadow toward a light reaches as far as the light does.
   */
  reach?: number | null;
  /**
   * The penumbra's half slope toward a light of no size (a point or spot light): its shadow's edge widens by this much for each unit from the occluder; zero by default, a point light's hard edge.
   */
  softness?: number | null;
  /**
   * Which solid is fitted to the rest box: a sphere, a capsule along the long axis, the box itself, or by default the one the box's proportions suggest. A body whose kit's collider stands for it casts that collider's solid whatever this says.
   */
  shape?: SdfOccluderFit | null;
};

export type WorldQualityPreset = {
  /**
   * The soft-shadow tier the preset selects.
   */
  shadows: ShadowTier;
  /**
   * Whether the preset enables ambient occlusion.
   */
  ambientOcclusion: boolean;
  /**
   * The scalar render-scale ceiling the preset selects.
   */
  renderScale: number;
  /**
   * Whether the preset reconstructs the world's views over time (world.temporal).
   */
  temporal?: boolean;
  /**
   * Whether the preset moves each view's render extent with the load (world.render-scale auto).
   */
  dynamicResolution?: boolean;
  /**
   * The number of held shadow slots, from 0 through 4.
   */
  shadowLights?: number;
  /**
   * The number of additional shadow handoff slots, from 0 through 2.
   */
  shadowFadeSlots?: number;
  /**
   * The length of a shadow handoff in delivered ticks; zero selects instant changes.
   */
  shadowFadeTicks?: number;
  /**
   * How a crossing proceeds when its handoff capacity is occupied.
   */
  shadowOverflow?: WorldShadowOverflow;
  /**
   * The per-view floor tier the preset selects (Quarter by default).
   */
  renderScaleFloor?: WorldRenderScaleTier;
  /**
   * The sky's quality tier the preset selects (world.sky-quality).
   */
  sky?: WorldSkyTier;
  /**
   * The indirect tier override. Absent selects Off.
   */
  indirect?: SdfIndirectTier | null;
  /**
   * The independent sky field grid fraction, one or one half.
   */
  skyFieldScale?: number;
  /**
   * The optical scatter cost gate.
   */
  bloom?: BloomQuality;
  /**
   * Whether the preset lets the indirect volume's background rays take the device's ray hardware where it has it (world.rays); the software walk answers the same hits elsewhere.
   */
  rayQueries?: boolean;
  /**
   * The distant shadow map the device draws past the far cascade (its reach, texels and the light turn a held map tolerates): far shadows by rasterization, which need no ray hardware. Absent draws none.
   */
  distantShadows?: WorldDistantShadows | null;
  /**
   * How often the device refreshes the far shadow cascade and the light turn a held cascade tolerates (WorldFarShadows). Absent refreshes it every frame.
   */
  farShadows?: WorldFarShadows | null;
  /**
   * How often the views pass shades the tiles whose inputs hold still (SdfViewsRate). Absent shades every tile on every frame.
   */
  viewsRate?: SdfViewsRate | null;
  /**
   * The nested-view table the preset runs (WorldNestedViewQuality), in place of the world's render.nested, so each device chooses what its windows, portals and filmed screens give up at each size. Absent runs the world's table.
   */
  nested?: WorldNestedViewQualityList | null;
  /**
   * The irradiance work each presented frame grants the volume on this device (WorldRenderIndirectBudget), in place of the world's render.indirect.budget, so each device chooses how much lighting work it affords a frame. Absent runs the world's budget.
   */
  indirectBudget?: WorldRenderIndirectBudget | null;
  /**
   * The texels along each side of a full-resolution shadow cascade (the near, far and secondary entries) on this device, a power of two from MinShadowTexels through MaxShadowTexels: a shadow tier below High and a nested view's row halve it as they halve the engine's. Each entry's depth, exit and glass layers are sized by its square, so it sets what every world's shadows hold on the device. Absent keeps the engine's 2048.
   */
  shadowTexels?: number | null;
  /**
   * The screen-space reflections the device traces in its temporal views (SdfScreenReflections): the square of pixels one mirror ray serves and the steps it may march. Absent, every view reflects the irradiance volume alone, where reflections do not pay on the device.
   */
  reflections?: SdfScreenReflections | null;
  /**
   * The surface and glass shading sample rates and tap budgets (SdfSurfaceQuality): reduced-rate ambient occlusion and shadow blocker search cells, penumbra filter taps, contact-hardening floor and glass frost taps. Absent runs Default.
   */
  surface?: SdfSurfaceQuality | null;
  /**
   * The residency-parking timings on this device (SdfResidencyParking): pressed/let-go wait, idle wait, parked-lighting lifetime and wake hold, in seconds. Absent runs None.
   */
  parking?: SdfResidencyParking | null;
  /**
   * The particles a view draws on this device (SdfParticleQuality): how many its emitters generate together and the output pixels a texel of their light spans. Absent runs Default.
   */
  particles?: SdfParticleQuality | null;
  /**
   * The tolerances the preset runs in place of the world's render.tolerance (SdfTolerance), for a table whose balance of form, edges, light and lag differs from the look's own. Absent runs the world's.
   */
  tolerance?: SdfTolerance | null;
  /**
   * The share of the tolerances the preset runs (Scaled): one runs them as authored, two runs every member twice as coarse, so a device that cannot afford a look keeps the look's balance at a coarser whole.
   */
  toleranceScale?: number;
};

export type WorldReaction = WorldReactionDiffuse | WorldReactionDecay | WorldReactionTransform | WorldReactionEmit | WorldReactionExpose | WorldReactionFlow | null;

export type WorldReactionDecay = {
  $type?: "decay";
  /**
   * The field decayed.
   */
  field: string;
  /**
   * The fraction per step, in [0, 1].
   */
  rate: WorldLatticeScalar | null;
};

export type WorldReactionDiffuse = {
  $type?: "diffuse";
  /**
   * The field diffused.
   */
  field: string;
  /**
   * The fraction per step, in [0, 1].
   */
  rate: WorldLatticeScalar | null;
};

export type WorldReactionEmit = {
  $type?: "emit";
  /**
   * The keyed int state row whose nonzero cells name the emitting bodies.
   */
  tag: string;
  /**
   * The field deposited into.
   */
  field: string;
  /**
   * The amount per step; the cell clamps to the field's range.
   */
  amount: WorldLatticeScalar | null;
};

export type WorldReactionExpose = {
  $type?: "expose";
  /**
   * The field sampled at the body.
   */
  field: string;
  /**
   * The comparison.
   */
  comparison: ExpressionComparisonNonNullable;
  /**
   * The constant compared against.
   */
  value: WorldLatticeScalar | null;
  /**
   * The keyed int state row written, keyed by body index.
   */
  row: string;
};

export type WorldReactionFlow = {
  $type?: "flow";
  /**
   * The field transported.
   */
  field: string;
  /**
   * The fraction of a cell's per-direction share that actually moves each step, in [0, 1].
   */
  rate: WorldLatticeScalar | null;
  /**
   * The other lattice rows forming the terrain basis a downhill direction is measured against; empty or omitted means the field flows over its own height alone.
   */
  over?: (string | null)[] | null;
  /**
   * The scalar fixed-kind state row an edge cell's outward share accumulates into each step (a clamped add), or null to treat every lattice edge as a wall.
   */
  spillRow?: string | null;
  /**
   * The optional pair of rows receiving the signed transfers through each cell, along X and Z.
   */
  flux?: (string | null)[] | null;
};

export type WorldReactionTransform = {
  $type?: "transform";
  /**
   * The conditions, all of which must hold.
   */
  when: (WorldFieldCondition | null)[];
  /**
   * The writes, applied in order.
   */
  then: (WorldFieldWrite | null)[];
};

export type WorldReconnect = {
  /**
   * What a matching reconnect takes back (WorldReconnectResume).
   */
  resume?: WorldReconnectResume;
  /**
   * What a park whose grace ran out does (WorldReconnectExpiry).
   */
  expiry?: WorldReconnectExpiry;
};

export type WorldReconnectExpiry = "Remove" | "Stand" | "Arrival";

export type WorldReconnectResume = "Body" | "Grants" | "Fresh";

export type WorldReference = {
  /**
   * The reference's own name — SafeName-shaped, unique within the section.
   */
  name: SafeName;
  /**
   * The referenced world's document name (e.g. "modules/dive", see WorldDocumentName), authored verbatim and relative to the referring document. Mutually exclusive with Owner/World.
   */
  document?: string | null;
  /**
   * The remote world's owning platform user id (a UUID) — worlds ARE users, so naming the owner names the world's account. Required together with World; refused alone.
   */
  owner?: string | null;
  /**
   * The remote world's own SafeName-shaped id within its owner's account. Required together with Owner; refused alone.
   */
  world?: SafeName | null;
};

export type WorldRelativeChannel = {
  /**
   * An authored unit name shared by producers and consumers.
   */
  unit: string;
  /**
   * Units per device sample, applied before host quantization.
   */
  sensitivity: number;
  /**
   * The positive absolute displacement limit in authored units.
   */
  maximumPerStep: number;
};

/**
 * An air kind's height profile: its density falls by a factor of e over each Falloff world units above Base, and rises as much below it, so a ray's optical depth through it has a closed form.
 */
export type WorldRenderAirHeight = {
  /**
   * The height at which the kind's density is its authored one. Absent is zero.
   */
  base?: BindableScalar;
  /**
   * The rise over which the density thins by a factor of e, at least SdfAtmosphere.MinFalloff world units. Absent keeps density uniform.
   */
  falloff?: BindableScalar;
};

export type WorldRenderAtmosphere = {
  /**
   * The fog: an exponential medium, level or thinning with height. Absent is no fog.
   */
  fog?: WorldRenderFog | null;
  /**
   * The haze: aerial perspective that scatters the sky and the light of the bodies that cast light, brightest toward them. Absent is no haze.
   */
  haze?: WorldRenderHaze | null;
  /**
   * The medium: water below a level surface, with its own extinction and colour. Absent is no medium.
   */
  medium?: WorldRenderMedium | null;
};

/**
 * The stylized curvature enrichment, keyed on mean curvature estimated from the baked triangle's interpolated vertex normals in world units. Every field is optional individually — absent resolves to the engine's default. The three gains share one shading gate: while all are zero their enrichment is skipped. The surface pass supplies the same curvature for edge weathering without querying the field.
 */
export type WorldRenderCurvature = {
  /**
   * How far a concave crease darkens, in [0, 1] at a cavity whose curvature reaches InkLow. Zero darkens none.
   */
  cavity?: BindableScalar;
  /**
   * How far a convex ridge brightens, in [0, 1] at a ridge whose curvature reaches InkLow. Zero brightens none.
   */
  rim?: BindableScalar;
  /**
   * The ink outline's strength where the curvature magnitude spikes. Zero draws none.
   */
  ink?: BindableScalar;
  /**
   * The curvature magnitude (1 / fillet radius, in world units) at which the outline starts and the ridge and cavity terms saturate.
   */
  inkLow?: BindableScalar;
  /**
   * The curvature magnitude at which the outline saturates.
   */
  inkHigh?: BindableScalar;
  /**
   * BindableColor's grammar: the outline colour.
   */
  inkColor?: BindableColor;
};

export type WorldRenderDefaults = {
  /**
   * The boot soft-shadow tier.
   */
  shadows?: ShadowTier;
  /**
   * Whether ambient occlusion boots on.
   */
  ambientOcclusion?: boolean;
  /**
   * The scalar boot render-scale ceiling in [0.125, 1].
   */
  renderScale?: number;
  /**
   * The boot reconstruction sharpness: the spatial resolve's blend (0 bilinear .. 1 Catmull-Rom) and the strength of the sharpen a temporally resolved view gets at its rect's own extent.
   */
  upscaleSharpness?: number;
  /**
   * Whether the world's own views boot reconstructing over time (world.temporal): each jitters its samples and resolves them over its history, native or reduced. The world's own views include every layout slot that names a camera; the camera views screens film and session views never do.
   */
  temporal?: boolean;
  /**
   * Whether views boot adapting their grids (world.render-scale auto). Saved per-view quality and tier rows supply their floors. A native ceiling is lowered to three-quarter while adaptation is enabled, since a native view reconstructs nothing.
   */
  dynamicResolution?: boolean;
  /**
   * The world.quality low preset.
   */
  low?: WorldQualityPreset | null;
  /**
   * The world.quality medium preset.
   */
  medium?: WorldQualityPreset | null;
  /**
   * The world.quality high preset.
   */
  high?: WorldQualityPreset | null;
  /**
   * The scene's direct lights and curvature shading. Absent contributes neither.
   */
  lighting?: WorldRenderLighting | null;
  /**
   * The repeatable sky-layer stack. Absent contributes zero sky radiance.
   */
  sky?: WorldRenderSky | null;
  /**
   * The sky's bindable ambient and reflection gains, each defaulting to one. Zero disables that lighting contribution.
   */
  environment?: WorldRenderEnvironment | null;
  /**
   * Fog, height fog, haze and a medium between the camera and what it sees. An absent section gives clear air.
   */
  atmosphere?: WorldRenderAtmosphere | null;
  /**
   * The display transform every view of the world puts its exposed scene light through before the view's display pass encodes it for the display (WorldToneCurve). The letterbox color, every pane (display-referred) and the HUD are never toned. Optional; absent applies no curve.
   */
  tone?: WorldToneCurve | null;
  /**
   * The far distance in world units: the depth at which every view's geometry ends — the mesh raster's far plane, the reach of the bake and the indirect volume, and the depth the fog and depth ramps are measured against. Geometry beyond it is never drawn, so an infinite plane ends on a visible horizon curve at this depth unless the atmosphere absorbs it (render.atmosphere). Optional; absent resolves to MaxFarDistance. Must lie within [MinFarDistance, MaxFarDistance]. Re-read on every definition revision (a world.row.set render lands on the next frame); world.budget echoes it with its derived costs.
   */
  farDistance?: number | null;
  /**
   * The boot number of held directional shadow slots, from 0 through 4.
   */
  shadowLights?: number;
  /**
   * The boot number of additional shadow handoff slots, from 0 through 2.
   */
  shadowFadeSlots?: number;
  /**
   * The boot length of a shadow handoff in delivered ticks; zero selects instant changes.
   */
  shadowFadeTicks?: number;
  /**
   * How a crossing proceeds when its handoff capacity is occupied.
   */
  shadowOverflow?: WorldShadowOverflow;
  /**
   * The sky's boot quality tier (world.sky-quality): a layer below it writes no entry, and below High each kind draws its reduced form.
   */
  skyQuality?: WorldSkyTier;
  /**
   * The world's diffuse indirect-light tier, sources and application.
   */
  indirect?: WorldRenderIndirect | null;
  /**
   * The boot sky field grid fraction, one or one half, independent of view render scale.
   */
  skyFieldScale?: number;
  /**
   * The camera exposure each view maps the luminance it shades to the display by, before the tone curve. Absent applies a gain of one.
   */
  exposure?: WorldRenderExposure | null;
  /**
   * The world's default shade style (ShadeStyleDocument), which every material that authors no style of its own takes: its ink, and the styled mark the live world.styled off suppresses with the Shade default it inks. On unless it says enabled: false; absent is off.
   */
  styled?: ShadeStyleDocument | null;
  /**
   * Optional camera scatter. Absent is off.
   */
  bloom?: CameraBloom | null;
  /**
   * How far the key light's shadow cascades reach (WorldRenderShadowCoverage). Absent draws no shadow cascades; world.budget prints the coverage with each cascade's texel.
   */
  shadowCoverage?: WorldRenderShadowCoverage | null;
  /**
   * The world's render lanes (WorldRenderLane): up to four named bindable scalars, resolved at each frame's presented tick and read by every surface and volume as render lanes 4 to 7 (SdfLanes) in the order the composed document holds them, so a static placement sharing one baked mesh follows world state without a slot. Rows merge across imports by name. Absent or a missing entry reads zero; world.lighting echoes them as authored.
   */
  lanes?: (WorldRenderLane | null)[] | null;
  /**
   * The world's particle emitters (WorldRenderParticles), at most MaxEmitters, each a field of generated particles drawn about every view. Rows merge across imports by name. Absent draws none.
   */
  particles?: (WorldRenderParticles | null)[] | null;
  /**
   * The default shading program inherited by materials without their own.
   */
  shade?: ShadeReference;
  /**
   * The world's device profiles (WorldDeviceProfile): for each graphics device, the quality table it runs and the memory it may use. The engine selects one by the adapter it runs on and by name (world.device-profile). Absent authors none, and no cap applies.
   */
  devices?: (WorldDeviceProfile | null)[] | null;
  /**
   * What a nested view gives up at each presented size (WorldNestedViewQuality). Absent gives up nothing.
   */
  nested?: (WorldNestedViewQuality | null)[] | null;
  /**
   * Whether the indirect volume's background rays (its probe trace, the relight's shadow rays and the camera sample) boot taking the device's ray hardware where it has it, through the scene's acceleration structures (world.rays). The software walk answers the same hits wherever it is off or the device has none. Absent is off.
   */
  rayQueries?: boolean;
  /**
   * The distant shadow map the world boots drawing past the far cascade (WorldDistantShadows); a quality preset's row replaces it. Absent draws none.
   */
  distantShadows?: WorldDistantShadows | null;
  /**
   * How often the world boots refreshing the far shadow cascade (WorldFarShadows); a quality preset's row replaces it. Absent refreshes it every frame.
   */
  farShadows?: WorldFarShadows | null;
  /**
   * How often the views pass shades the tiles whose inputs hold still (SdfViewsRate). Absent shades every tile on every frame.
   */
  viewsRate?: SdfViewsRate | null;
  /**
   * What the world shows of itself to a far viewer (WorldFarProduct): the product a sky view asking for it draws. Declared, the boot world builds it from the start; absent, a product is built with the defaults only once a sky view asks for it, and a world nothing views from afar builds none.
   */
  farProduct?: WorldFarProduct | null;
  /**
   * The screen-space reflections the world boots tracing in its temporal views (SdfScreenReflections): the square of pixels one mirror ray serves and the steps it may march; a quality preset's row replaces it. Absent, every view reflects the irradiance volume alone.
   */
  reflections?: SdfScreenReflections | null;
  /**
   * The screen-space ambient occlusion profile. Omitted or zero in radius or strength gives unit visibility.
   */
  ambientObscurance?: SdfAmbientOcclusion | null;
  /**
   * The appearance of screen surfaces while they have no picture. Absent is black.
   */
  screenStandby?: WorldScreenStandby | null;
  /**
   * The surface and glass shading sample rates and tap budgets the world boots with (SdfSurfaceQuality); a quality preset's row replaces it. Absent runs Default.
   */
  surface?: SdfSurfaceQuality | null;
  /**
   * The share of the frame's idle GPU time (what its own work leaves of the display's period) the background work an author awaits may take ahead of the next frame: the bakes a cold boot, an edit or a reload owes the views (the forms drawing nothing of their own and their first detail), until they land, when the owed allowance falls back to its own share. Awaited work fills idle time and never stretches a frame past its period; streaming in play takes the ordinary shares. Within [0, 1]; absent or zero grants nothing past the ordinary owed allowance. Read off the live definition every frame.
   */
  awaitedWorkShare?: number | null;
  /**
   * The residency-parking timings the world boots with (SdfResidencyParking); a quality preset's row replaces it. Absent runs None.
   */
  parking?: SdfResidencyParking | null;
  /**
   * How far the world's views may stand from their reference (SdfTolerance): the pixels a surface and a shading edge may sit from their place, the pixels a smooth light term may be shared across and the frames a standing pixel's shading may wait. The look's own statement of what it can lose, which a quality table scales (ToleranceScale) or replaces. Absent runs Bound, what the display itself resolves.
   */
  tolerance?: SdfTolerance | null;
};

export type WorldRenderEnvironment = {
  /**
   * The diffuse irradiance gain. Absent is one; zero disables harmonic lighting.
   */
  ambient?: BindableScalar;
  /**
   * The reflection gain. Absent is one; zero disables reflection lookups.
   */
  reflection?: BindableScalar;
};

export type WorldRenderExposure = {
  /**
   * Manual or automatic. Absent is manual.
   */
  mode?: SdfExposureMode;
  /**
   * The manual exposure value at ISO 100, in [−6, 20]: about 15 for a sunlit day, 7 for a lit room, 3 for a dim one. An automatic exposure starts there and holds it while its meter has no reading. Absent applies a gain of one in Manual mode. Auto starts in the middle of its bounds.
   */
  ev100?: BindableScalar;
  /**
   * The lowest EV100 an automatic exposure adapts to: the darkest scene it brightens. In [−6, 20]; absent is −6.
   */
  minimum?: BindableScalar;
  /**
   * The highest EV100 an automatic exposure adapts to, at or above Minimum. In [−6, 20]; absent is 20.
   */
  maximum?: BindableScalar;
  /**
   * The stops an automatic exposure brightens the metered image by, in [−10, 10]. Absent is zero.
   */
  compensation?: BindableScalar;
  /**
   * The time constant an automatic exposure eases toward its meter with, in seconds, in [0, 60]; zero follows the meter at once. Absent is zero.
   */
  adaptation?: number | null;
  /**
   * The share of the local adaptation, in [0, 1]: how far each surface's exposure moves from the view's toward what its own illumination would meter against the view's image meter, within six stops either way, so a dim ceiling beside a sunlit window lifts and the sunlit ground seen through the window compresses, as the eye adapts across a scene. Zero exposes the whole view alike; absent is zero. Read only with an automatic exposure.
   */
  local?: number | null;
  /**
   * A bindable EV100 that pins the exposure while it is above zero, in [0, 20]: every view then renders manual at that value with no local adaptation, whatever Mode and the bounds say, and zero (the value of an unbound or released hold) leaves the authored exposure exactly as it was. The bounds still size each point and spot light's range, so a hold never changes the lights the volume traces. Absent is no hold.
   */
  hold?: BindableScalar;
  /**
   * The automatic exposure's dead band, in stops, in [0, 4]: the exposure holds while the meter reads within this far of the reading it last settled on, and follows the meter once a reading leaves the band. Absent is zero, which follows every change.
   */
  band?: number | null;
  /**
   * The percentile, in [0, 1), below which the image meter leaves the darkest pixels out. Bindable, so a world keys it on a view clock of the viewer's height: a camera climbing into a black sky leaves the void out of its meter and exposes what the sun lights. Absent is zero.
   */
  low?: BindableScalar;
  /**
   * The percentile, above Low and at most one, above which the image meter leaves the brightest pixels out. Absent is one.
   */
  high?: number | null;
  /**
   * How far the image meter weights the image toward its centre, in [0, 1]: a pixel counts 1 − Center · r², r its distance from the centre over the half diagonal. Absent is zero, every pixel alike.
   */
  center?: number | null;
  /**
   * The assumed scene reflectance in (0, 1] that local adaptation and curvature reference white measure against. Absent is 0.18 (standard 18% middle grey).
   */
  localReflectance?: number | null;
  /**
   * The maximum stops in [0, 16] local adaptation may shift a surface's exposure either way. Absent is 6.
   */
  localRange?: number | null;
};

export type WorldRenderFog = {
  /**
   * The density per world unit, at the base when Height is authored. Absent is zero.
   */
  density?: BindableScalar;
  /**
   * BindableColor's grammar: the colour the fog in-scatters. Absent is the sky in the pixel's direction, so a distant surface fades into the horizon behind it.
   */
  color?: BindableColor;
  /**
   * The height fog's profile. Absent is a fog alike at every height.
   */
  height?: WorldRenderAirHeight | null;
  /**
   * The luminance, in nits, an authored Color of one in-scatters at. Absent is zero for a supplied colour. Fog that reads the sky takes the sky's own radiance.
   */
  luminance?: BindableScalar;
  /**
   * The Henyey-Greenstein anisotropy of the light of the bodies that cast light (every directional light) which the fog scatters toward the eye, in [0, 0.9]: the fog glows about them, brightest toward a low sun, the more sharply the higher it is. Absent or zero scatters none, so the fog is its colour alone.
   */
  anisotropy?: BindableScalar;
};

export type WorldRenderHaze = {
  /**
   * The share of the light the haze takes over the far distance, in [0, 0.99]. Absent is zero, which draws none.
   */
  amount?: BindableScalar;
  /**
   * The Henyey-Greenstein anisotropy of its scattering toward the bodies, in [0, 0.9]: zero, the default, scatters alike in every direction.
   */
  anisotropy?: BindableScalar;
  /**
   * The haze's height profile, the amount taken at its base. Absent is a haze alike at every height.
   */
  height?: WorldRenderAirHeight | null;
};

export type WorldRenderIndirect = {
  /**
   * Bindable source gains in [0, 1]; absent gains are one.
   */
  sources?: WorldRenderIndirectSources | null;
  /**
   * Feedback sweeps after the direct sweep, capped by the selected tier. Absent uses that tier's limit.
   */
  bounces?: number | null;
  /**
   * Bindable receiver-only controls. They do not change the traced radiance.
   */
  apply?: WorldRenderIndirectApply | null;
  /**
   * The boot tier, Off by default. The live session lever and selected quality preset override it.
   */
  tier?: SdfIndirectTier;
  /**
   * The irradiance work each second grants the volume and the lighting age it reports past; absent bounds nothing.
   */
  budget?: WorldRenderIndirectBudget | null;
  /**
   * Fixed angular and radiometric grids for indirect captures; absent leaves them continuous.
   */
  lightingGrid?: WorldRenderIndirectLightingGrid | null;
  /**
   * Where the volume's windows stand and how its middle level spaces its probes; absent keeps the engine's neutral placement.
   */
  window?: WorldRenderIndirectWindow | null;
};

export type WorldRenderIndirectApply = {
  /**
   * Final indirect diffuse gain.
   */
  intensity?: BindableScalar;
  /**
   * Final indirect diffuse tint.
   */
  tint?: BindableColor;
  /**
   * How much existing ambient occlusion dims indirect diffuse, zero disabling that attenuation.
   */
  contact?: BindableScalar;
};

/**
 * The irradiance volume's budget: a light change costs a relight of the probes' cached hits and a geometry change costs a trace, each granted a count for each presented frame (never a rate of wall time, so a slow frame owes no more probe work than a fast one), and overload lengthens the lighting's age rather than the frame. A device's quality row (IndirectBudget) chooses its own. Every member is optional; an absent one leaves that part unbounded.
 */
export type WorldRenderIndirectBudget = {
  /**
   * The probes relit each presented frame, at least one.
   */
  relightPerFrame?: number | null;
  /**
   * The probes whose hits are traced each presented frame, at least one.
   */
  tracePerFrame?: number | null;
  /**
   * The lighting age, in seconds, past which the volume reports it is behind; positive.
   */
  age?: number | null;
};

export type WorldRenderIndirectLightingGrid = {
  /**
   * Directional azimuth and elevation step in degrees, from zero through 180.
   */
  directionDegrees?: number | null;
  /**
   * Fractional radiance step per power-of-two range, from zero through one.
   */
  radiance?: number | null;
  /**
   * Fractional step per power-of-two range, from zero through one, of the light an opening (a window or portal onto another place) sends the indirect light: only a picture whose mean crosses a line recaptures it.
   */
  openings?: number | null;
};

export type WorldRenderIndirectSources = {
  /**
   * Explicit diffuse light gain.
   */
  lights?: BindableScalar;
  /**
   * Material emission gain.
   */
  emission?: BindableScalar;
  /**
   * Acquired screen-face emission gain.
   */
  screens?: BindableScalar;
  /**
   * Physical sky radiance at world exits.
   */
  sky?: BindableScalar;
  /**
   * Reflected preceding-sweep radiance gain, once per bounce.
   */
  feedback?: BindableScalar;
};

export type WorldRenderIndirectWindow = {
  /**
   * The share, from 0 to 0.5, of the finest window's horizontal extent the window leads the anchoring view's gaze by; absent centres it on the view.
   */
  lookAhead?: number | null;
  /**
   * The middle level's probe spacing in metres along X, Y and Z, each from 0.5 to 32: a world of storeys spaces Y finer so a probe plane falls in every storey. Absent spaces it 4 m on every axis.
   */
  middleSpacing?: DocumentVector3;
};

export type WorldRenderLane = {
  /**
   * The lane's name, unique among the composed document's lanes. A creation's render-lane member (DocumentRenderLaneAttribute) that writes it reads this lane; the load resolves it to the lane's index (WorldRenderLaneNames).
   */
  name: string;
  /**
   * The bindable scalar the lane reads: a literal, a state.<row> binding, or keys on a clock.
   */
  value: BindableScalar;
};

/**
 * One light. The $type string is the JSON discriminator; a new kind is a new derived record, its JsonDerivedTypeAttribute line, and its kind in SdfLightKind.
 */
export type WorldRenderLight = WorldRenderLightDirectional | WorldRenderLightRim | WorldRenderLightPoint | WorldRenderLightSpot | WorldRenderLightOccluder | WorldRenderLightTube | null;

/**
 * A Lambert directional light, such as the sun.
 */
export type WorldRenderLightDirectional = {
  $type?: "directional";
  /**
   * The direction from a lit surface toward the light, any nonzero length (normalized host-side before upload). Absent is zenith (+Y).
   */
  direction?: BindableDirection;
  /**
   * The light's colour, scaled to unit luminance so the light gives exactly its illuminance. Refused beside Temperature. Absent is white, or the temperature's.
   */
  color?: BindableColor;
  /**
   * The illuminance on a surface facing the light, in lux: a clear midday sun gives about 100,000, an overcast day about 10,000, the full moon about 0.3. Absent is zero.
   */
  illuminance?: BindableScalar;
  /**
   * The light's angular radius, in [0, atan 0.3] radians: the penumbra half-slope is its tangent, so 0 casts a hard shadow. Read only when the light shadows. Absent is 0, a point source: the engine chooses no softness, and the standard package authors the soft edge its own lights cast.
   */
  angularRadius?: BindableAngle;
  /**
   * How this light competes for shadow slots. Absent is Never. A directional without a presented shadow slot is scaled by ambient occlusion instead.
   */
  shadow?: WorldShadowMode | null;
  /**
   * The unique identity a section key and the shadow allocator address. Required when Shadow is Always or Auto.
   */
  name?: string | null;
  /**
   * The light's colour as a black body's at this temperature, in kelvin, in [1000, 40000]: noon sunlight about 5,500, a sunset about 3,000. Refused beside Color.
   */
  temperature?: BindableScalar;
  /**
   * The body the light comes from, a place in the world's frame: the light's direction is then toward that place from where the viewer stands, its illuminance falls with the square of the distance, and its angular radius is the body's as seen from there. Absent is a light at infinity, which Direction alone places.
   */
  source?: WorldRenderLightSource | null;
  lightName?: string | null;
  /**
   * Gets the placement frame whose presentation includes this light.
   */
  presentationFrame?: string | null;
  /**
   * Gets the finite nonnegative gain of this light's diffuse contribution to indirect transport. Absent is one; zero excludes it from the traced indirect light while leaving direct shading unchanged. Rim and attenuation-only lights have no diffuse contribution. Literals, state bindings and keys use the same domain.
   */
  bounce?: BindableScalar;
};

/**
 * A smooth attenuation field. Position is world space, or an offset in an anchored entity/part/placement frame. Missing anchors disable it. Radius is positive; Weight is in [0, 1]. It shares the lights table's capacity.
 */
export type WorldRenderLightOccluder = {
  $type?: "occluder";
  /**
   * The world-space position, or the offset in the anchor's frame.
   */
  position?: BindableVector3;
  /**
   * The field's radius, positive.
   */
  radius?: BindableScalar;
  /**
   * An entity, entity part, or placement frame.
   */
  anchor?: WorldAnchor | null;
  /**
   * The attenuation, in [0, 1].
   */
  weight?: BindableScalar;
  /**
   * The name a section key addresses the light by, unique among the lights.
   */
  name?: string | null;
  lightName?: string | null;
  /**
   * Gets the placement frame whose presentation includes this light.
   */
  presentationFrame?: string | null;
  /**
   * Gets the finite nonnegative gain of this light's diffuse contribution to indirect transport. Absent is one; zero excludes it from the traced indirect light while leaving direct shading unchanged. Rim and attenuation-only lights have no diffuse contribution. Literals, state bindings and keys use the same domain.
   */
  bounce?: BindableScalar;
};

/**
 * A closed-form orbit a light's source rides: the conic a gravity.orbits row of the same elements places a body on (WorldGravityOrbit), read on a presentation clock, so a recipient that holds the render section and the clock places the source with no simulation state.
 */
export type WorldRenderLightOrbit = {
  /**
   * The clock, by name in the timeline section, whose phase is the orbit's: one turn of the clock is one period.
   */
  clock: string;
  /**
   * The positive semi-major axis, in metres.
   */
  semiMajorAxis: number;
  /**
   * The eccentricity, zero for a circle and below FixedConicOrbit.MaxEccentricity.
   */
  eccentricity?: number;
  /**
   * The tilt of the orbit's plane from the world's XZ plane, about its line of nodes.
   */
  inclinationDegrees?: number;
  /**
   * The heading of the line of nodes about +Y from +X.
   */
  ascendingNodeDegrees?: number;
  /**
   * The angle in the plane from the line of nodes to the periapsis.
   */
  periapsisDegrees?: number;
  /**
   * The fraction of a turn past the periapsis at the clock's phase zero.
   */
  phase?: number;
};

/**
 * A point light, such as a bulb: its luminous intensity alike in every direction, falling off as the inverse square of the distance under a window that ends it smoothly and exactly at its range, the distance past which its light would show below SdfPhotometry.RangeThreshold of display white at the world's brightest exposure. An unanchored light is static, so the irradiance volume traces it: its light bounces off the static meshes, and each probe records whether it sees the light, so a surface the volume covers takes the light only where the probes about it see it, and a fixture lights nothing through the wall or slab between them. A light anchored to the root of a placement no body carries (no shape, and a row without an attach, inhabit or deal facet) stands where the document puts that row and is static too. Any other anchored light moves with its anchor, lights through every wall and bounces nothing.
 */
export type WorldRenderLightPoint = {
  $type?: "point";
  /**
   * The world-space position for a static (unanchored) light. Absent is the world origin. An offset in the anchor frame when an anchor is authored.
   */
  position?: BindableVector3;
  /**
   * An entity, entity part, or placement frame. A missing live target disables the light.
   */
  anchor?: WorldAnchor | null;
  /**
   * The light's colour, scaled to unit luminance. Refused beside Temperature.
   */
  color?: BindableColor;
  /**
   * The luminous intensity, in candela. Refused beside Power; absent with it is zero.
   */
  intensity?: BindableScalar;
  /**
   * The name a section key addresses the light by, unique among the lights.
   */
  name?: string | null;
  /**
   * The luminous power, in lumens, emitted alike in every direction: a 60 W incandescent bulb gives about 800. Refused beside Intensity.
   */
  power?: BindableScalar;
  /**
   * The light's colour as a black body's, in kelvin, in [1000, 40000]: a warm bulb about 2,700. Refused beside Color.
   */
  temperature?: BindableScalar;
  lightName?: string | null;
  /**
   * Gets the placement frame whose presentation includes this light.
   */
  presentationFrame?: string | null;
  /**
   * Gets the finite nonnegative gain of this light's diffuse contribution to indirect transport. Absent is one; zero excludes it from the traced indirect light while leaving direct shading unchanged. Rim and attenuation-only lights have no diffuse contribution. Literals, state bindings and keys use the same domain.
   */
  bounce?: BindableScalar;
};

/**
 * A view-dependent silhouette brighten: luminance · color · pow(1 − saturate(dot(normal, −rayDirection)), power), added after the material shade.
 */
export type WorldRenderLightRim = {
  $type?: "rim";
  /**
   * The rim's colour.
   */
  color?: BindableColor;
  /**
   * The luminance the brighten adds at a silhouette, in nits. Absent is zero, which adds nothing.
   */
  luminance?: BindableScalar;
  /**
   * The falloff exponent — larger confines the highlight nearer the silhouette. Absent is one (linear).
   */
  power?: BindableScalar;
  /**
   * The name a section key addresses the light by, unique among the lights.
   */
  name?: string | null;
  lightName?: string | null;
  /**
   * Gets the placement frame whose presentation includes this light.
   */
  presentationFrame?: string | null;
  /**
   * Gets the finite nonnegative gain of this light's diffuse contribution to indirect transport. Absent is one; zero excludes it from the traced indirect light while leaving direct shading unchanged. Rim and attenuation-only lights have no diffuse contribution. Literals, state bindings and keys use the same domain.
   */
  bounce?: BindableScalar;
};

/**
 * The body a directional light comes from (Source): a sphere standing at a place of the world's frame, or riding closed-form orbits about that place. Each frame the presentation reads where the body stands and where the frame's first view stands, and from the two derives the light's direction (toward the body), its illuminance (the authored illuminance at Distance, falling with the square of the distance) and, for a light that authors no angular radius, the angular radius the body shows. A sun disc drawn about the light that authors no radius shows the same angular radius, so the disc is the body's own outline wherever the body's geometry is too far to draw. While no view has been placed, or an orbit's clock reads no phase, the light keeps its authored direction and illuminance.
 */
export type WorldRenderLightSource = {
  /**
   * Where the body stands, or the focus of the first of its Orbits, in the world's coordinates. Absent is the origin.
   */
  position?: DocumentVector3;
  /**
   * The orbits the body rides, at most MaxOrbits: the first about Position, and each further one about the point the orbits before it reach, so a star of a pair rides the pair's orbit and then its own about their common centre. Absent stands still.
   */
  orbits?: (WorldRenderLightOrbit | null)[] | null;
  /**
   * The body's radius, in metres, zero or more. Zero is a point, which shows no size.
   */
  radius?: number;
  /**
   * The distance from the body, in metres, at which the light gives its authored illuminance. Absent is the first orbit's semi-major axis; absent with no orbit, the light gives its authored illuminance at every distance.
   */
  distance?: number | null;
};

/**
 * A spot light, such as a downlight: a point light whose light leaves in a cone about its aim, at full strength inside the inner angle and smoothly to none at the outer, with the point light's windowed falloff, range, and tracing and occlusion by the irradiance volume while unanchored.
 */
export type WorldRenderLightSpot = {
  $type?: "spot";
  /**
   * The world-space position, or the offset in the anchor's frame.
   */
  position?: BindableVector3;
  /**
   * The direction the light shines along, any nonzero length; in the anchor's frame when an anchor is authored. Absent is straight down.
   */
  direction?: BindableDirection;
  /**
   * An entity, entity part, or placement frame. A missing live target disables the light.
   */
  anchor?: WorldAnchor | null;
  /**
   * The cone's outer half angle, in (0, π/2] radians. Absent is 45 degrees.
   */
  angle?: BindableAngle;
  /**
   * The half angle inside which the light is at full strength, in [0, Angle] radians. Absent is three quarters of Angle.
   */
  innerAngle?: BindableAngle;
  /**
   * The light's colour, scaled to unit luminance. Refused beside Temperature.
   */
  color?: BindableColor;
  /**
   * The luminous intensity along the aim, in candela. Refused beside Power; absent with it is the engine default.
   */
  intensity?: BindableScalar;
  /**
   * The luminous power, in lumens, emitted alike across the outer cone. Refused beside Intensity.
   */
  power?: BindableScalar;
  /**
   * The light's colour as a black body's, in kelvin, in [1000, 40000]. Refused beside Color.
   */
  temperature?: BindableScalar;
  /**
   * The name a section key addresses the light by, unique among the lights.
   */
  name?: string | null;
  lightName?: string | null;
  /**
   * Gets the placement frame whose presentation includes this light.
   */
  presentationFrame?: string | null;
  /**
   * Gets the finite nonnegative gain of this light's diffuse contribution to indirect transport. Absent is one; zero excludes it from the traced indirect light while leaving direct shading unchanged. Rim and attenuation-only lights have no diffuse contribution. Literals, state bindings and keys use the same domain.
   */
  bounce?: BindableScalar;
};

/**
 * A tube light, such as a fluorescent or neon tube: a straight segment from From to To whose every length element emits alike in every direction, so a surface beside it is lit softly and evenly along its length and a glossy one reflects it as a streak. It falls off with the point light's window, measured from the segment's nearest point, and is traced and occluded by the irradiance volume while static as a point light is. A curve is a chain of tubes, end to end; each is one light of the lights table, and the culling keeps only those near what a view shades.
 */
export type WorldRenderLightTube = {
  $type?: "tube";
  /**
   * The segment's first end: world space for a static light, an offset in the anchor's frame when an anchor is authored. Absent is the origin.
   */
  from?: BindableVector3;
  /**
   * The segment's second end, in the same frame as From. Absent is the origin.
   */
  to?: BindableVector3;
  /**
   * An entity, entity part, or placement frame. A missing live target disables the light.
   */
  anchor?: WorldAnchor | null;
  /**
   * The tube's radius, in metres, zero or more: the nearest the light's distance is taken as and how far its reflection's lobe widens. Absent is zero, which the point light's nearest distance stands in for.
   */
  radius?: number;
  /**
   * The light's colour, scaled to unit luminance. Refused beside Temperature.
   */
  color?: BindableColor;
  /**
   * The luminous intensity of each metre of the tube, in candela per metre. Refused beside Power; absent with it is the engine default point intensity per metre.
   */
  intensity?: BindableScalar;
  /**
   * The luminous power of the whole segment, in lumens, emitted alike in every direction: a 1.2 m fluorescent tube gives about 3,000. Refused beside Intensity.
   */
  power?: BindableScalar;
  /**
   * The light's colour as a black body's, in kelvin, in [1000, 40000]. Refused beside Color.
   */
  temperature?: BindableScalar;
  /**
   * The name a section key addresses the light by, unique among the lights.
   */
  name?: string | null;
  lightName?: string | null;
  /**
   * Gets the placement frame whose presentation includes this light.
   */
  presentationFrame?: string | null;
  /**
   * Gets the finite nonnegative gain of this light's diffuse contribution to indirect transport. Absent is one; zero excludes it from the traced indirect light while leaving direct shading unchanged. Rim and attenuation-only lights have no diffuse contribution. Literals, state bindings and keys use the same domain.
   */
  bounce?: BindableScalar;
};

export type WorldRenderLighting = {
  /**
   * The lights in authored order; each view shades only those that can reach what it shows (SdfLightGrid and SdfLightSelection). Shadow-capable directionals compete for the quality row's shadow slots by mode and tick-resolved luminance.
   */
  lights?: (WorldRenderLight | null)[] | null;
  /**
   * The stylized curvature enrichment — cavity darkening, curvature rim light, and an ink outline. Optional; absent (and all-zero) shades exactly as a world that declares none.
   */
  curvature?: WorldRenderCurvature | null;
  /**
   * The clock the section's keys read, by name in the timeline section. Required with Keys and refused without them.
   */
  clock?: string | null;
  /**
   * The section's keys, ascending in time. A field a key states is keyed on Clock through the keys that state it, blended by the field's type and eased by each key's ease; a field no key states keeps its authored value.
   */
  keys?: (WorldRenderLightingKey | null)[] | null;
};

export type WorldRenderLightingKey = {
  /**
   * Where on the section's clock the key sits, in the clock's span units, in [0, span).
   */
  at: number;
  /**
   * How time eases from this key to the next key that states each field. Absent is Linear.
   */
  ease?: WorldEase | null;
  /**
   * The lights this key moves, by name: each the same kind as the light of that name, stating only the fields it moves. A light's name and shadowing are structure, which a key never states.
   */
  lights?: {
    [k: string]: WorldRenderLight | null;
  } | null;
  /**
   * The curvature fields this key moves.
   */
  curvature?: WorldRenderCurvature | null;
};

export type WorldRenderMedium = {
  /**
   * The surface's height. Absent is zero.
   */
  surface?: BindableScalar;
  /**
   * The extinction per world unit below the surface. Absent is zero.
   */
  extinction?: BindableScalar;
  /**
   * BindableColor's grammar: the colour the medium in-scatters, which a deep view through it reaches. Absent is white at the supplied luminance.
   */
  color?: BindableColor;
  /**
   * The luminance, in nits, a Color of one in-scatters at. Absent is zero.
   */
  luminance?: BindableScalar;
  /**
   * The linear RGB in-scatter in nits. Supply this or the colour and luminance.
   */
  radiance?: DocumentVector3;
};

export type WorldRenderParticleBurst = {
  /**
   * The particles one landing throws, 1 to MaxCount.
   */
  count: number;
  /**
   * The seconds each thrown particle flies, in (0, 4].
   */
  life: number;
  /**
   * The speed the fastest leaves at; each leaves at between half of it and all of it.
   */
  speed: number;
  /**
   * The share of a thrown particle's speed that is upward, in [0, 1]; the rest is outward. Absent is a half.
   */
  lift?: number;
  /**
   * The acceleration that pulls each down. Absent is standard gravity.
   */
  gravity?: number;
};

export type WorldRenderParticleLanding = {
  /**
   * The texels along each side of the shelter's layer, a power of two from MinTexels through MaxTexels: finer follows thinner covers. Absent is 512.
   */
  texels?: number;
};

export type WorldRenderParticles = {
  /**
   * The emitter's name, unique among the composed document's emitters. Rows merge across imports by name.
   */
  name: string;
  /**
   * The half extents of the cell the field fills about each view, positive on every axis. The cell shrinks, holding the density, where the particles it would hold pass the frame's share of SdfParticleEmitter.MaxParticles.
   */
  extent: DocumentVector3;
  /**
   * A particle's width, positive.
   */
  width: number;
  /**
   * The velocity the field drifts at, in world space. Absent is still.
   */
  velocity?: DocumentVector3;
  /**
   * The particles in each cubic metre of the cell. Bindable, so a world keys it on a clock or binds it to a state row. Absent is zero, which draws none.
   */
  density?: BindableScalar;
  /**
   * The share of the emitter's speed a particle's own may exceed it by, in [0, 1], so the field shears as it drifts instead of moving as one. Absent is zero.
   */
  speedSpread?: number;
  /**
   * The seconds of travel a particle's streak covers, in [0, 1]. Absent is zero, a point.
   */
  exposure?: number;
  /**
   * BindableColor's grammar: the share of the light reaching a particle that it returns toward the eye: the sky's about it, each directional light's and each point light's that reaches it, none of them shadowed. Absent returns none.
   */
  scatter?: BindableColor;
  /**
   * BindableColor's grammar: the colour a particle emits, at Luminance. Absent is white at the supplied luminance.
   */
  emission?: BindableColor;
  /**
   * The luminance, in nits, a particle emits an Emission of one at. Absent is zero, which emits none.
   */
  luminance?: BindableScalar;
  /**
   * The share of the cell's half extent a particle's light fades to nothing over at the cell's faces, in (0, 1], so none appears at full strength where the field repeats. Absent is a quarter.
   */
  fade?: number;
  /**
   * The anisotropy a particle returns a light's by, strictly between −1 and 1 (the Henyey-Greenstein parameter): zero returns it alike every way, a positive value mostly onward, so a particle between the eye and a light is the brightest. Absent is zero.
   */
  phase?: number;
  /**
   * The seed every particle's place is hashed with. Absent is zero.
   */
  seed?: number;
  /**
   * How a particle lands (WorldRenderParticleLanding): it stops on the surface its view shows where it falls behind it, and none falls where the world shelters it from the way the field drifts. Absent, nothing lands: a particle is hidden only by the surfaces a view draws in front of it.
   */
  lands?: WorldRenderParticleLanding | null;
  /**
   * What a particle throws where it lands (WorldRenderParticleBurst). Absent throws nothing. Read only while Lands.
   */
  burst?: WorldRenderParticleBurst | null;
  /**
   * The world position the cell stands at: every view draws that one cell, whose density is cut, holding its size, where it would pass the frame's share of particles. A particle that leaves it by one face returns by the opposite one, and one that lands takes no shelter, since it comes from its cell and not from the sky: it lands on whatever its view shows below it. Absent, the field fills a cell about each view.
   */
  at?: DocumentVector3;
  /**
   * Whether a particle starts each crossing of the cell's fastest axis at rest and gathers speed steadily, crossing in the time Velocity gives, as a thing let fall does: its speed there runs from nothing to twice the velocity's. Absent is false, a steady drift.
   */
  accelerates?: boolean;
  /**
   * The turn of the cell about the world's up, degrees, so its axes lie along an edge that runs across the world's (a drip line under a diagonal eave). Extent and the fastest axis are the turned cell's; Velocity stays in world axes. Absent is zero.
   */
  yaw?: number;
  /**
   * The shade program whose particle phase gives the light each particle returns, written once a particle (its light, what every texel of its streak adds at full coverage) from its particle.* members: the light arriving at it, the share of the exposure a texel holds it for, its speed, place, age and piece, and Scatter and Emission. Absent, a particle returns its emission and its scatter of the light arriving at it, each spread over its streak by that share, as a drop does.
   */
  shade?: ShadeReference;
};

/**
 * The enumerated world render-scale tiers a player picks at the console and a view's floor names, over the continuous render-scale ceiling a view carries (SdfViewSnapshot.RenderScale). A view's output keeps its rect's extent; below native it traces and shades a grid of that extent times its render scale, rounded up on each axis to a step of the render graph's extent quantization (RenderGraphExtent.Quantize, sixteen steps per power-of-two octave), and its own resolve pass reconstructs the grid into the output at world.upscale-sharpness. A layout transition's dip moves that grid inside the ceiling (SdfViewSnapshot.ResolvedRenderScale); the enumerated set lives only at the user surface. WorldRenderScaleTiers is the one definition of the names and scales, which the quality presets' floors, the console world.render-scale verb and the per-view floors read; a ceiling is a scalar. Each extent below is a lone whole-display view at 1280x800.
 */
export type WorldRenderScaleTier = "Native" | "ThreeQuarter" | "Half" | "Quarter" | "Eighth";

export type WorldRenderShadowCoverage = {
  /**
   * The depth from the eye the near cascade covers, positive and below Far.
   */
  near: number;
  /**
   * The depth from the eye the far cascade covers, at most the far distance it is clipped to.
   */
  far: number;
  /**
   * How far past a cascade toward the light a caster may stand and still shadow it; absent is zero.
   */
  casters?: number;
};

export type WorldRenderSky = {
  /**
   * The layers, lowest first.
   */
  layers?: (WorldRenderSkyLayer | null)[] | null;
  /**
   * The clock the section's keys read, by name in the timeline section. Required with Keys and refused without them.
   */
  clock?: string | null;
  /**
   * The section's keys, ascending in time. A field a key states is keyed on Clock through the keys that state it; a field no key states keeps its authored value.
   */
  keys?: (WorldRenderSkyKey | null)[] | null;
  /**
   * Which way is up for the sky. Absent is world +y.
   */
  frame?: WorldRenderSkyFrame | null;
};

/**
 * A cone mask: the directions within Spread of Toward, in the sky frame.
 */
export type WorldRenderSkyCone = {
  /**
   * The cone's axis in the sky frame, any nonzero length.
   */
  toward: DocumentVector3;
  /**
   * The cone's angular radius in radians, in (0, π].
   */
  spread: number;
};

export type WorldRenderSkyFrame = {
  /**
   * The sky's up direction in world space, any nonzero length. Absent is world +y.
   */
  up?: DocumentVector3;
};

export type WorldRenderSkyKey = {
  /**
   * Where on the section's clock the key sits, in the clock's span units, in [0, span).
   */
  at: number;
  /**
   * How time eases from this key to the next key that states each field. Absent is Linear.
   */
  ease?: WorldEase | null;
  /**
   * The layers this key moves, by name: each the same kind as the layer of that name, stating only the fields it moves. A gradient states every stop the layer has, in order. Counts, seeds, kinds, a layer's name, blend, mask, visibility, tier and clock and the sun disc's light are structure, which a key never states.
   */
  layers?: {
    [k: string]: WorldRenderSkyLayer | null;
  } | null;
};

/**
 * One sky layer. The $type string is the JSON discriminator. Every layer also carries what any layer carries: its blend, opacity, mask, transform, clock, visibility and the lowest quality tier it draws at.
 */
export type WorldRenderSkyLayer = WorldRenderSkyLayerGradient | WorldRenderSkyLayerDisc | WorldRenderSkyLayerStars | WorldRenderSkyLayerClouds | WorldRenderSkyLayerAurora | WorldRenderSkyLayerNoise | WorldRenderSkyLayerPattern | WorldRenderSkyLayerPanorama | WorldRenderSkyLayerPanel | WorldRenderSkyLayerView | WorldRenderSkyLayerFar | null;

/**
 * Aurora curtains: rays rising from a wavering base, fading upward from Color to Top, moving with the layer's clock.
 */
export type WorldRenderSkyLayerAurora = {
  $type?: "aurora";
  /**
   * The curtains' peak brightness. Absent is zero, which draws nothing.
   */
  intensity?: BindableScalar;
  /**
   * BindableColor's grammar: the colour at a curtain's base. Absent is green.
   */
  color?: BindableColor;
  /**
   * BindableColor's grammar: the colour at a curtain's top. Absent is violet.
   */
  top?: BindableColor;
  /**
   * The curtains' mean base elevation, in radians. Absent is about 17°.
   */
  base?: BindableAngle;
  /**
   * How far above its base a curtain rises, in radians. Absent is about 20°.
   */
  height?: BindableAngle;
  /**
   * How far the base wavers, in radians. Absent is about 5°.
   */
  fold?: BindableAngle;
  /**
   * The rays per turn of azimuth. Absent is 96.
   */
  rays?: number | null;
  /**
   * The base's waves per turn of azimuth. Absent is 5.
   */
  waves?: number | null;
  /**
   * The hash seed.
   */
  seed?: number | null;
  /**
   * The name a section key addresses the layer by, unique among the layers.
   */
  name?: string | null;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * The procedural cloud layer: a deterministic hashed-lattice noise on a dome above the camera, thresholded by coverage and fading into the horizon.
 */
export type WorldRenderSkyLayerClouds = {
  $type?: "clouds";
  /**
   * The fraction of the sky the layer covers, in [0, 1]. Absent is zero.
   */
  coverage?: BindableScalar;
  /**
   * The width of a cloud's edge, in (0, 1]. Absent is the engine default.
   */
  softness?: BindableScalar;
  /**
   * The size of one cloud cell in layer units (the layer sits at unit height). Absent is the engine default.
   */
  scale?: BindableScalar;
  /**
   * The hash seed folded into the lattice.
   */
  seed?: number | null;
  /**
   * BindableColor's grammar: the cloud colour. Absent is white.
   */
  color?: BindableColor;
  /**
   * The layer's wind, in layer units per second along world X and Z, integrated on the tick clock. A rate: it keys only on a tick clock, and binds no state row. Absent holds still.
   */
  drift?: BindableVector2;
  /**
   * The layer's rotation about the zenith in radians per second; positive is counter-clockwise seen from below. A rate, as Drift is. Absent is none.
   */
  spin?: BindableScalar;
  /**
   * The Coriolis twist at 45° elevation, in radians, falling off toward the horizon and the zenith. Positive winds counter-clockwise. Absent is none.
   */
  curl?: BindableAngle;
  /**
   * The wind of the shaping field relative to the cloud field, in layer units per second. A rate, as Drift is. Absent holds the shapes.
   */
  shear?: BindableVector2;
  /**
   * The name a section key addresses the layer by, unique among the layers.
   */
  name?: string | null;
  /**
   * The fractal octaves at the high tier, one to eight. Absent is four.
   */
  octaves?: number | null;
  /**
   * How far the first fractal sum bends the second's domain, in cells. Absent is 0.6.
   */
  warp?: number | null;
  /**
   * The heightfield's rise per unit thickness, the steepness its lighting reads. Absent is 0.7.
   */
  relief?: number | null;
  /**
   * Beer's-law extinction per unit thickness: how quickly a cloud turns opaque. Absent is 3.5.
   */
  extinction?: number | null;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * The visible disc about one directional light's direction: an additive glow, with Edge a flat disc, or with Texture the image a screen shows across the disc.
 */
export type WorldRenderSkyLayerDisc = {
  $type?: "skyDisc";
  /**
   * The Lights slot of a directional light. Absent is the shadow light, or the first directional when none shadows.
   */
  light?: number | null;
  /**
   * The disc's angular half-radius, in (0, π/2] radians. Absent is the angular radius of the body its light comes from (WorldRenderLightSource), or the engine default for a light that names no body with a size.
   */
  radius?: BindableAngle;
  /**
   * The peak additive brightness. Absent is zero, which draws nothing.
   */
  intensity?: BindableScalar;
  /**
   * The name a section key addresses the layer by, unique among the layers.
   */
  name?: string | null;
  /**
   * BindableColor's grammar: the disc's tint. Absent is white.
   */
  color?: BindableColor;
  /**
   * The texture body shape: the screen whose image the disc shows. Absent is the glow.
   */
  texture?: WorldRenderSkyTexture | null;
  /**
   * The name of the directional light the disc is drawn about, which outranks Light: a name stays true when another document's lights merge in ahead of it. A name no directional light carries draws nothing.
   */
  follows?: string | null;
  /**
   * The share of the disc's radius its rim fades over, in (0, 1]: coverage is one inside the inner radius and falls smoothly to zero at the radius. Without a texture, a present edge draws a flat disc of the colour times the intensity whose alpha is that coverage, so an add blend draws a bright disc and an over blend an opaque one; with a texture it is the image's rim. Absent is the glow, and a textured disc's rim of a fiftieth of the radius. A structural value: a key never states it.
   */
  edge?: number | null;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * Far geometry: the same mechanism as View over a residency that holds only the named prototypes of this world, a planet or a ring of monoliths or a city on the horizon, rendered by the one sdf.world engine sized to its angular bound, so its cost scales with the pixels it covers and is counted under its own instance. Its image alpha is its coverage: the rest of the sky shows around it.
 */
export type WorldRenderSkyLayerFar = {
  $type?: "far";
  /**
   * The layer's name, required, as View's.
   */
  name?: string | null;
  /**
   * The prototypes the residency holds, by their ids in prototypes. Required, at least one.
   */
  prototypes?: (string | null)[] | null;
  /**
   * The point the camera sits at, in this world. Absent is its origin.
   */
  anchor?: DocumentVector3;
  /**
   * The rotation about up applied to the viewer's frame, in degrees. Absent is none.
   */
  turn?: number | null;
  /**
   * As Scale.
   */
  scale?: number | null;
  /**
   * As Refresh.
   */
  refresh?: number | null;
  /**
   * The depth its march ends at, in world units. Absent is 1000.
   */
  farDistance?: number | null;
  /**
   * As Shadows.
   */
  shadows?: boolean | null;
  /**
   * As AmbientOcclusion.
   */
  ambientOcclusion?: boolean | null;
  /**
   * As Fallback.
   */
  fallback?: BindableColor;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * The colour gradient over elevation: piecewise-linear between stops, clamped to the end stops.
 */
export type WorldRenderSkyLayerGradient = {
  $type?: "gradient";
  /**
   * Two to SdfSky.MaxStops stops, strictly ascending in elevation.
   */
  stops?: (WorldRenderSkyStop | null)[] | null;
  /**
   * The name a section key addresses the layer by, unique among the layers.
   */
  name?: string | null;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * A fractal noise field over the sky, coloured from Low to High and covered where it rises past one less its coverage, sliding with the layer's clock.
 */
export type WorldRenderSkyLayerNoise = {
  $type?: "noise";
  /**
   * BindableColor's grammar: the colour where the noise is lowest. Absent is black.
   */
  low?: BindableColor;
  /**
   * BindableColor's grammar: the colour where it is highest. Absent is white.
   */
  high?: BindableColor;
  /**
   * The share of the sky the noise covers, in [0, 1]. Absent is one.
   */
  coverage?: BindableScalar;
  /**
   * The covered edge's width as a share of the noise's range, in (0, 1]. Absent is 0.25.
   */
  softness?: number | null;
  /**
   * The lattice cells per unit of direction. Absent is four.
   */
  scale?: number | null;
  /**
   * The fractal octaves at the high tier, one to eight. Absent is four.
   */
  octaves?: number | null;
  /**
   * Each octave's amplitude relative to the one before it, in (0, 1). Absent is one half.
   */
  gain?: number | null;
  /**
   * The hash seed.
   */
  seed?: number | null;
  /**
   * The name a section key addresses the layer by, unique among the layers.
   */
  name?: string | null;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * A rectangular emitter at infinity, evaluated analytically in reflections. Its default visibility is lighting only and its default blend is add.
 */
export type WorldRenderSkyLayerPanel = {
  $type?: "panel";
  /**
   * The direction toward its centre in the layer frame. Absent is +y.
   */
  direction?: DocumentVector3;
  /**
   * The angular half extents in radians, both positive. Absent is (0.3, 0.3).
   */
  size?: DocumentVector2;
  /**
   * The linear radiance. Absent is white.
   */
  color?: BindableColor;
  /**
   * The nonnegative radiance gain. Absent is one.
   */
  intensity?: BindableScalar;
  /**
   * The nonnegative angular edge softness. Absent is zero.
   */
  blur?: BindableScalar;
  /**
   * The name used by section keys and counted detail rows.
   */
  name?: string | null;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * The image a diegetic screen shows, sampled by direction: the screen's source, at infinity. Visibility defaults to the camera; lighting visibility projects the same acquired image into the residency's environment, following its completed publication and capture taint.
 */
export type WorldRenderSkyLayerPanorama = {
  $type?: "panorama";
  /**
   * The screen's surface index (Index), a screen the world declares. Required.
   */
  screen?: number | null;
  /**
   * How a direction maps to the image. Absent is equirectangular.
   */
  projection?: WorldSkyProjection | null;
  /**
   * The image's brightness scale. Absent is one.
   */
  intensity?: BindableScalar;
  /**
   * The name a section key addresses the layer by, unique among the layers.
   */
  name?: string | null;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * A painted pattern over azimuth and elevation, scrolling one cell a cycle of the layer's clock.
 */
export type WorldRenderSkyLayerPattern = {
  $type?: "pattern";
  /**
   * What it paints. Absent is a checker.
   */
  shape?: WorldSkyPatternShape | null;
  /**
   * Its two colours, in BindableColor's grammar. Absent is black and white.
   */
  colors?: BindableColor[] | null;
  /**
   * The cells per turn of azimuth, a whole number. Absent is 24.
   */
  cells?: number | null;
  /**
   * A stripe's or grid line's width as a share of a cell, in (0, 1). Absent is 0.1.
   */
  line?: number | null;
  /**
   * The edge's width as a share of a cell, in [0, 0.5]. Absent is 0.05.
   */
  softness?: number | null;
  /**
   * The name a section key addresses the layer by, unique among the layers.
   */
  name?: string | null;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * The procedural star field: a deterministic per-cell hash over an octahedral sky projection.
 */
export type WorldRenderSkyLayerStars = {
  $type?: "stars";
  /**
   * The star grid's cell count per octahedral axis. Absent is the engine default.
   */
  density?: number | null;
  /**
   * The peak per-star brightness. Absent is zero, which draws nothing.
   */
  brightness?: BindableScalar;
  /**
   * The hash seed folded into every cell.
   */
  seed?: number | null;
  /**
   * Scintillation for a share of the stars. Optional; absent twinkles none.
   */
  twinkle?: WorldRenderSkyTwinkle | null;
  /**
   * The name a section key addresses the layer by, unique among the layers.
   */
  name?: string | null;
  /**
   * The share of the cells that carry a star, in (0, 1]. Absent is the engine default.
   */
  sparsity?: number | null;
  /**
   * A star's angular radius as a share of one cell's angular pitch, in (0, 0.5]. Absent is the engine default.
   */
  size?: number | null;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * Another world in the sky: a second sdf.world instance (sky$<name>) rendering the destination's session from an anchor in it, turned with the viewer's camera. Without Follow the camera stays at the anchor, so the destination is a backdrop at infinity; with it the camera moves as the viewer does, so the destination is a place at a distance that grows as the viewer nears it, and the two worlds share one frame. It renders only while the viewer's previous frame showed it, and only the rectangle its mask covers (a cone, the cone its Bound subtends, or the whole frustum with neither). The camera alone sees it, since the environment map binds no screen. At most SdfSky.MaxInfinityViews view and far layers a world, nested worlds included; a view that cannot render draws its Fallback colour.
 */
export type WorldRenderSkyLayerView = {
  $type?: "view";
  /**
   * The layer's name, required: the instance is sky$name and its counted rows carry the name, so it is one part free of $ and ~, unique among the layers.
   */
  name?: string | null;
  /**
   * The destination world, by the name a session screen's destination takes. Required. The view is a standing read: it shows the destination while something runs it and starts it only when its destinations row starts for reads (Starts), drawing its fallback meanwhile.
   */
  destination?: string | null;
  /**
   * The point in the destination the camera sits at, whatever the viewer does; with Follow, the point of the destination this world's origin stands at. Absent is its origin.
   */
  anchor?: DocumentVector3;
  /**
   * The rotation about up that carries the viewer's frame into the destination's, in degrees. Absent is none: the destination's axes are the viewer's.
   */
  turn?: number | null;
  /**
   * The instance's render scale against the viewer's pixel density, in (0, 1]; below the high sky tier it renders at half of it. Absent is one half.
   */
  scale?: number | null;
  /**
   * It renders at most once every this many frames, at least one. Absent is two.
   */
  refresh?: number | null;
  /**
   * The depth its march ends at, in world units. Absent is 1000.
   */
  farDistance?: number | null;
  /**
   * Whether the instance is dressed with the key light's soft shadow. Absent is off.
   */
  shadows?: boolean | null;
  /**
   * Whether the instance is dressed with ambient occlusion. Absent is off.
   */
  ambientOcclusion?: boolean | null;
  /**
   * BindableColor's grammar: the colour drawn where the view cannot render, before its first image and past the nesting depth or the cap. Absent is black.
   */
  fallback?: BindableColor;
  /**
   * Whether the camera moves with the viewer's. Absent is not.
   */
  follow?: boolean | null;
  /**
   * The sphere that bounds what the view shows, in the destination's coordinates. Absent is none.
   */
  bound?: WorldRenderSkyLayerWorldSkyViewBound | null;
  /**
   * Whether the view draws only the destination's geometry, so this world's sky shows around it. Absent is not: the destination's own sky fills the view.
   */
  coverage?: boolean | null;
  /**
   * Whether the view draws the destination's far product (its settled static scene, gathered at the cell its own render.farProduct asks for) rather than a residency of the whole destination: no bake, none of its bodies, creations or screens, and only the product's triangles held. A view that asks for it and has no product yet draws the destination whole until one is built from that residency. Absent is not.
   */
  farProduct?: boolean | null;
  /**
   * The maximum attention (WorldAttention) this sky layer grants its destination (Unobserved, Glimpsed or Watched); absent grants Watched (bounded as every observation is by what the owning world's own attention passes on).
   */
  attention?: WorldAttention | null;
  layerName?: string | null;
  /**
   * Gets how the layer composes over the colour beneath it. Absent is its kind's: over for a gradient, clouds, noise, a pattern and a panorama, add for stars, a sun disc, an aurora and a panel.
   */
  blend?: WorldSkyBlend | null;
  /**
   * Gets the layer's opacity, in [0, 1], which scales its alpha. Zero draws nothing and counts no work. Absent is one.
   */
  opacity?: BindableScalar;
  /**
   * Gets where the layer draws. Absent is everywhere.
   */
  mask?: WorldRenderSkyMask | null;
  /**
   * Gets the luminance, in nits, a colour of one shows at in this layer: every colour and brightness the layer carries scales by it (a gradient's stops, a disc's, the stars', the clouds', an aurora's, a noise's, a pattern's, a panel's, a panorama's image, a view's fallback), so the sky is as bright beside its lights as the real one: a clear sky's horizon about 7,000, a night sky well under one. Absent is SdfSky.DefaultLuminance (1 nit, unit radiance).
   */
  luminance?: BindableScalar;
  /**
   * Gets the layer's own transform about the sky frame. Absent is none.
   */
  transform?: WorldRenderSkyTransform | null;
  /**
   * Gets the clock, by name in the timeline section, whose phase moves the layer's own motion: an aurora's curtains, a noise field's slide, a pattern's scroll. Absent holds them still.
   */
  clock?: string | null;
  /**
   * Gets who sees the layer. Absent is its kind's: the camera and the lighting for a gradient, the camera alone for every other kind.
   */
  visibility?: WorldSkyVisibility | null;
  /**
   * Gets the lowest quality tier the layer draws at; below it the layer writes no entry and counts no work. Absent is Low, every tier.
   */
  tier?: WorldSkyTier | null;
};

/**
 * The sphere that bounds what a View shows.
 */
export type WorldRenderSkyLayerWorldSkyViewBound = {
  /**
   * The sphere's centre, in the destination's coordinates.
   */
  center: DocumentVector3;
  /**
   * The sphere's radius, in world units, positive.
   */
  radius: number;
};

/**
 * Where a sky layer draws: an elevation band of the sky frame, or a cone about a direction. Exactly one of Band and Cone.
 */
export type WorldRenderSkyMask = {
  /**
   * The band's lowest and highest elevation in radians, two angles in [−π/2, π/2], ascending.
   */
  band?: DoubleList | null;
  /**
   * The cone.
   */
  cone?: WorldRenderSkyCone | null;
  /**
   * The width of the mask's edge, an angle in radians. Absent is a hard edge.
   */
  feather?: number | null;
};

/**
 * One gradient stop.
 */
export type WorldRenderSkyStop = {
  /**
   * The direction's Y component this stop sits at, in [−1, 1].
   */
  elevation?: BindableScalar;
  /**
   * BindableColor's grammar: the colour at this elevation. Absent is white.
   */
  color?: BindableColor;
};

/**
 * The texture body shape: the image a diegetic screen shows, drawn across a body's disc, as a panorama samples its screen.
 */
export type WorldRenderSkyTexture = {
  /**
   * The screen's surface index (Index), a screen the world declares.
   */
  screen: number;
};

/**
 * A sky layer's own transform about the sky frame: a turn about its up, then a tilt about its right axis. Each angle may bind or key on a clock, so a layer turns over a day.
 */
export type WorldRenderSkyTransform = {
  /**
   * The turn about the sky frame's up. Absent is none.
   */
  turn?: BindableAngle;
  /**
   * The tilt about the sky frame's right axis. Absent is none.
   */
  tilt?: BindableAngle;
};

/**
 * Scintillation: a hash-chosen share of the stars dip and recover on the simulation clock, each at its own harmonic and phase of one authored rate, so no two twinkle in step. Presentation-only, keyed on the tick.
 */
export type WorldRenderSkyTwinkle = {
  /**
   * The fraction of stars that twinkle, in [0, 1]. Zero twinkles none.
   */
  share?: BindableScalar;
  /**
   * How far a twinkling star dips below its steady brightness, in [0, 1].
   */
  depth?: BindableScalar;
  /**
   * The fundamental scintillation rate in hertz. A rate: it keys only on a tick clock, and binds no state row.
   */
  rate?: BindableScalar;
};

export type WorldResponseHolding = number[];

export type WorldRigid = {
  /**
   * The body's mass, in the same units gravity.attractors masses use. Must be strictly positive after fixed-point compilation and yield representable room-scale mass/inertia properties — a rigid body with no compiled mass is not a rigid body, it is a decoration.
   */
  mass: number;
  /**
   * The coefficient of restitution against the static world and against another rigid body, in [0, 1]. Zero (the default) is a dead-stop collision; one is a lossless bounce.
   */
  restitution?: number;
  /**
   * The Coulomb friction coefficient at a contact point, against the static world and — as the pair's average — against another rigid body: the tangential (slip) impulse the contact solver applies is clamped to this times the contact's own normal impulse magnitude, coupled through the body's own inertia rather than decaying linear and angular velocity independently. Applied only while in contact, so it never slows a free-flying body. Non-negative (a coefficient over 1 is physically ordinary); zero (the default) is frictionless.
   */
  friction?: number;
  /**
   * The rolling-resistance lever, in metres at scale one: each contact point resists the body's rolling (its angular velocity about the axes tangent to the surface, relative to what it touches) with a torque of at most this lever times the point's normal force, so a rolling ball or a rocking disc settles instead of rolling forever, and a heavier load resists more. It scales with the body like its collider, against another rigid body the pair's average applies. It is also the patch radius bounding torsional resistance about the contact normal, so a body spun on a curved point settles too. Non-negative; zero (the default) applies none.
   */
  rollingResistance?: number;
  /**
   * The linear-velocity decay rate, per second — applied as (1 - rate·dt) each tick, so the same authored value decays velocity the same way whatever the world's simulation rate. Non-negative; zero (the default) applies none.
   */
  linearDamping?: number;
  /**
   * The angular-velocity decay rate, per second, on the same terms as LinearDamping. Non-negative; zero (the default) applies none.
   */
  angularDamping?: number;
  /**
   * Whether the body strikes while it flies (WorldRigidStrike), or null (the default) for a body that meets nothing however fast it moves.
   */
  strike?: WorldRigidStrike | null;
};

export type WorldRigidStrike = {
  /**
   * The strike's name, which a rule's strike(each, name, <name>) reads.
   */
  name: string;
  /**
   * The speed, in metres a second, the body's centre must exceed to strike. Non-negative.
   */
  speed: number;
};

export type WorldRole = {
  /**
   * The role's name, unique within the document.
   */
  name: string;
  /**
   * The Name of this world's own addon that drives the role: the same pinned driver a visitor prefers, or one the author substitutes. Exactly one of this and Accept.
   */
  driver?: string | null;
  /**
   * Whether this world runs a visitor's own preferred driver, resolved by its pin.
   */
  accept?: boolean;
  /**
   * The Name an arriving companion moves under. Absent: the default peer kit. A companion re-adopted by its own home placement wears that placement's kit instead.
   */
  kit?: string | null;
  /**
   * The look an arriving companion wears. Absent: the default look.
   */
  look?: string | null;
};

export type WorldRoute = {
  /**
   * The route's name, unique within the document.
   */
  name: string;
  /**
   * The seat program that plays it.
   */
  program: string;
  /**
   * The chapters, played in order.
   */
  chapters: (WorldRouteChapter | null)[];
  /**
   * The 1-based seat that plays it.
   */
  seat?: number;
  /**
   * The clearance, in metres, a straightened path keeps from the edge of the walkable ground on top of the walker's own radius the navigation domains already keep.
   */
  margin?: number;
  /**
   * The places the route's key views are taken at: after the timed run, a capture pass frames each named place's region from four sides once its bakes settle (world.benchmark marks). Absent takes none.
   */
  captures?: (string | null)[] | null;
};

export type WorldRouteChapter = {
  /**
   * The chapter's name, unique within its route; a report addresses the chapter by it.
   */
  name: string;
  /**
   * The steps.
   */
  steps: (WorldRouteStep | null)[];
  /**
   * The simulated time after which an unfinished chapter fails.
   */
  timeoutSeconds?: number;
};

/**
 * Measures distance for route admission in three dimensions or in a bounded slab.
 */
export type WorldRouteDistance = {
  /**
   * The slab normal. A missing normal measures spherical distance. In slab mode, radius bounds both the perpendicular distance from the plane and the distance projected onto it.
   */
  axis?: DocumentVector3;
  /**
   * Optional slab half-depth in world units. Omission uses the reach.
   */
  halfDepth?: number | null;
};

/**
 * Input edges and selection order for a route target. An omitted interaction leaves route composition to commands. Engaging targets are ranked by priority, then distance, then tie priority.
 */
export type WorldRouteInteraction = {
  /**
   * Channel whose rising edge composes the route.
   */
  enter?: string | null;
  /**
   * Channel whose rising edge releases the route.
   */
  leave?: string | null;
  /**
   * Whether to drop the operator's own-body route while composing.
   */
  exclusive?: boolean;
  /**
   * Larger values win before comparing distances.
   */
  priority?: number;
  /**
   * Larger values win when priorities and distances match.
   */
  tiePriority?: number;
};

export type WorldRouteStep = WorldRouteStepPoseBody | WorldRouteStepLine | WorldRouteStepGo | WorldRouteStepCross | WorldRouteStepFly | WorldRouteStepRest | WorldRouteStepPressAction | null;

export type WorldRouteStepCross = {
  $type?: "cross";
  /**
   * The heading walked: in the frame of the world the step starts in, or with Relative a turn from the facing the step starts with.
   */
  headingDegrees: number;
  /**
   * The place that ends the step, in whichever world the walk reaches, or null to walk Metres.
   */
  until?: string | null;
  /**
   * The pace.
   */
  pace?: string;
  /**
   * The distance walked, in metres: the whole step with no Until, otherwise the distance past which the step fails short of it. A crossing's jump across the world is no distance walked.
   */
  metres?: number;
  /**
   * Whether HeadingDegrees turns from the step's starting facing.
   */
  relative?: boolean;
};

export type WorldRouteStepFly = {
  $type?: "fly";
  /**
   * The point flown to, in the coordinates of the world the step starts in.
   */
  point: DocumentVector3;
  /**
   * The pace, a word the route's program reads (a held boost).
   */
  pace?: string;
  /**
   * The distance, in metres, at which the point is reached.
   */
  within?: number;
  /**
   * The documentId of the world the step starts in, or null for wherever the seat stands. The step fails when the seat starts it in another world.
   */
  world?: string | null;
  /**
   * The documentId of the world whose arrival ends the step, or null for a flight that stays in one world. With it, reaching the point without arriving fails the step.
   */
  enters?: string | null;
  /**
   * Whether the step is a landing: it flies at the point, a point of the ground or under it, until the body, or the body it rides, is grounded, and Within ends nothing.
   */
  lands?: boolean;
  /**
   * The place, in the world the step is played in, that ends the step, or null for a step the point, the arrival or the landing ends.
   */
  until?: string | null;
};

export type WorldRouteStepGo = {
  $type?: "go";
  /**
   * The place, or null for Point.
   */
  place?: string | null;
  /**
   * The point, or null for Place.
   */
  point?: DocumentVector3;
  /**
   * The pace, a word the route's program reads (walk, run).
   */
  pace?: string;
  /**
   * Whether the body steers straight at the goal with no navigation (a lift car's floor, a world with no domains), its corridor only Corridor.
   */
  direct?: boolean;
  /**
   * The distance, in metres, at which a point is reached.
   */
  within?: number;
  /**
   * Places the body may also stand in on the way.
   */
  corridor?: (string | null)[] | null;
  /**
   * The documentId of the world the step is played in, whose places Place and Corridor name, or null for the route's own document. The step fails when the seat stands in another world.
   */
  world?: string | null;
};

export type WorldRouteStepLine = {
  $type?: "line";
  /**
   * The line.
   */
  text: string;
};

export type WorldRouteStepPoseBody = {
  $type?: "pose";
  /**
   * The spawn point's id, or null for Point.
   */
  spawn?: string | null;
  /**
   * The point, or null for Spawn.
   */
  point?: DocumentVector3;
  /**
   * The heading a point pose faces.
   */
  yawDegrees?: number;
};

export type WorldRouteStepPressAction = {
  $type?: "press";
  /**
   * The action, a word the route's program maps to a button.
   */
  action: string;
  /**
   * The place that ends the wait, or null.
   */
  until?: string | null;
  /**
   * The time stood after the press with no Until, or the time past which the wait for it fails.
   */
  seconds?: number;
  /**
   * The documentId of the world whose place Until names, or null for the route's own document.
   */
  world?: string | null;
};

export type WorldRouteStepRest = {
  $type?: "rest";
  /**
   * The time stood.
   */
  seconds: number;
  /**
   * The heading faced, or null.
   */
  faceDegrees?: number | null;
  /**
   * The point looked toward, or null.
   */
  lookAt?: DocumentVector3;
};

/**
 * The row-to-entity assignment declaration — nothing about Sequence/Rows is kit-specific, so the same primitive distributes the kit table (a way of moving) and the look table (a way of looking) across the population. Resolved once at construction into each entry's fixed row index (precompute; zero steady-state cost). The kit assignment affects the simulation (it selects the compiled tuning/action bindings); the look assignment is presentation-only (it selects the appearance row). A Select overrides the sequence for each body whose own state.body registers map to a row, and follows them as the simulation writes them: its selectors are read in order, and the first whose register holds a value one of its cases names picks the row (Match``1). Selectors are rows keyed by name, so a document that imports another refines one of its selectors by name and adds selectors of its own beside it.
 */
export type WorldRowAssignment = {
  /**
   * The sequence that selects a row.
   */
  sequence: WorldSequence;
  /**
   * The per-body selectors in the order they are read, or null for the sequence alone.
   */
  select?: WorldRowSelectorList | null;
  /**
   * Gets the authored row-name view. The absence-coalesce lives in the accessor for the same reason Elements's does.
   */
  rows: DocumentIdentifierList;
};

/**
 * A per-body row selector inside a WorldRowAssignment: each body's own value of a state.body counter picks the row the case for that value names. A body whose register holds a value no case of any selector names keeps the row the assignment's sequence gives it. The register is body state, so the choice is the body's and goes where the body goes: a kit action or a rule's setBodyState moves the row, a replay moves it at the same tick, a checkpoint restores it with the register, and a crossing to another world carries the register with the body (a destination declaring the same register under the same kind selects by the carried value). The look assignment's selectors change only what a body wears; the kit assignment's selectors change how it moves and what it collides as, so a collider change is its own authored mapping and a look never changes a kit. A selector can also be guarded by an avatar claim (Avatar): it then reads only the bodies whose seated identity claims that avatar, so the rows an installed avatar module brings select its wearers and nobody else (WorldAvatarInstall). Such a selector may carry an Otherwise row, which a wearer whose register names no case takes, and may then name no register at all. A look selector may name the set of looks it switches its bodies among (Resident): a body wearing one of them keeps every other one's creation planned and baked beside the one it wears, so a switch within the set composes and bakes nothing. A body wearing no look of any such set holds only the creation it wears, and a switch to another look registers and bakes the new creation when it happens, the body drawn in its old one until the new one's meshes land.
 */
export type WorldRowSelector = {
  /**
   * The selector's name, unique within its assignment: the key a document importing another refines or drops this selector by.
   */
  name: string;
  /**
   * The state.body counter whose value selects, or empty for an avatar-guarded selector that gives its Otherwise row alone.
   */
  bodyState: string;
  /**
   * The value-to-row mapping, each value at most once.
   */
  cases: (WorldRowSelectorCase | null)[];
  /**
   * The content key of the avatar module whose wearers this selector reads (Avatar), or null for a selector every body reads.
   */
  avatar?: string | null;
  /**
   * The row a body the guard admits takes when its register names no case, or null for none; only an avatar-guarded selector carries one.
   */
  otherwise?: string | null;
  /**
   * The looks this selector switches its bodies among that a body wearing any one of them keeps resident, each named once: usually its cases' rows and the row a body wears while its register names no case. Only a look selector carries one, and null (the default) keeps nothing resident.
   */
  resident?: (string | null)[] | null;
};

/**
 * One case of a WorldRowSelector: the row a body's register value selects.
 */
export type WorldRowSelectorCase = {
  /**
   * The register value, a whole number; a counter holding a fraction matches no case.
   */
  value: number;
  /**
   * The kit or look row name the value selects.
   */
  row: string;
};

export type WorldRowSelectorList = (WorldRowSelector | null)[];

export type WorldRule = {
  /**
   * The rule's stable name — unique within the section. A CellName, the same validated-identifier type a state row and a cell key ride: dot-free and free of the reserved character set, refused by name at the JSON converter. The reserved $ prefix is refused on top of that, by RuleCompiler.CompileAll — exactly as it is for a state row name, and for the same reason: $ marks what the engine mints, and the engine mints no rule. A rule a .puck scope generates carries the $ inside its name instead (GeneratedName: turn$east).
   */
  name: CellName;
  /**
   * The effects applied in order when the rule fires.
   */
  effects: (ActionEffect | null)[];
  /**
   * The predicate that must hold, or null for always.
   */
  gate?: ActionPredicateNullable2 | null;
  /**
   * Whether the rule fires every tick the gate holds (Level, the default) or once per crossing (Edge). A rule that writes a row almost always wants Edge: level-firing an addState writes one journal entry per tick.
   */
  mode?: ActionTriggerMode;
  /**
   * A keyed state row to iterate, $zones to iterate the rule's own Zones table (its non-empty indices, each bound to $each), $bodies to iterate every live body in ascending index order (ForEachBodies), a set the host compiles (RuleCompileContext.CompileIteration; in Puck.World, $players, region(placement) and inputEvents(owner)), or null for one evaluation per tick. With a row named, the gate and effects evaluate once per cell the row holds at the top of the tick, with $each bound to that cell's key — the quantifier that lets one rule tick a status for every participant carrying it, or one rule judge every piece or card of a keyed row. An integer key also binds the each participant reference; a non-integer key binds $each alone. The latch is kept per key, by the key's interned CellKey ordinal, so a key keeps its latch wherever it sits in the row.
   */
  forEach?: StateChannelRefNonNullable;
  /**
   * The optional choice policy; common effects run only when entering a selected option.
   */
  decision?: WorldDecision | null;
  /**
   * The values computed once per evaluation, in declared order, read as $local:<name>.
   */
  locals?: (RuleLocal | null)[] | null;
  /**
   * The rule's zone table, or null: ordered zones over one token domain, in index order, an empty entry holding an index no zone answers. Every row position in the rule — a compareState's state, a $reduce:/$match: row, a $zone: endpoint's zone, a transfer's from/to, an expression's row — may spell $zones[<index>] to select an entry live, the index being an infix cell key (game[from], $each, $local:<name>, or any expression), so one rule serves every pile of a game. An evaluation applies only when every live index selects an entry — an index outside the table, or at an empty entry, reads the gate closed, so a table's gaps are the rule's own statement of which piles it is for. forEach: "$zones" iterates the table's own non-empty indices with $each bound to each.
   */
  zones?: (string | null)[] | null;
  /**
   * The declared pool and typed lexical binding to snapshot and visit once per live instance, or null for ordinary row/no iteration. It cannot appear beside ForEach.
   */
  poolForEach?: RulePoolIteration | null;
  /**
   * The most bindings of one sweep that may fire, or null for every binding the sweep visits. Only an iterating rule (ForEach or PoolForEach) takes it. Once that many bindings have fired (or been refused) in a tick, the sweep stops: the bindings after it keep their latches and wait for a later tick, exactly as if the sweep had not reached them. The work sheet prices the rule's firings, and the writes they count against exclusive cells, at this number rather than at the iterated row's capacity, so a rule whose gate already admits only a few bindings at a time (a batch window over an ordinal, a key matching one cell) states what it runs and is priced by it.
   */
  maxFirings?: number | null;
  /**
   * The row listing the readers the rule decides for (a seat's audience row, which private rows name as their readersFrom), or null for a rule that decides for the authority. A rule that plays a seat's part (a computer at an empty chair) names that seat's row, and the rule is served, to read or to write, only rows every reader the named row lists may read (ReadsPastAudience): a public row and a row private to the same readers, never a row private to anyone else. A family name pairs each binding of a sweep over a row family with the member at its family index, so a sweep over every table is served each table's private rows for that table's seat alone.
   */
  audience?: string | null;
};

/**
 * Axis-aligned local spatial bounds for a WorldPlacementScatter.
 */
export type WorldScatterBounds = {
  /**
   * Inclusive minimum corner relative to the placement frame, in metres.
   */
  min: DocumentVector3;
  /**
   * Exclusive maximum corner relative to the placement frame, in metres.
   */
  max: DocumentVector3;
};

/**
 * Sampling geometry for an on-demand procedural WorldPlacementScatter.
 */
export type WorldScatterDomainKind = "Planar" | "Volumetric" | "Radial";

/**
 * One creation variant emitted by a WorldPlacementScatter.
 */
export type WorldScatterPrototypeVariant = {
  /**
   * Declared creation prototype identifier.
   */
  prototypeId: string;
  /**
   * Relative selection weight among declared variants.
   */
  weight?: number;
  /**
   * Minimum deterministic scale multiplier for this variant.
   */
  scaleMin?: number;
  /**
   * Maximum deterministic scale multiplier for this variant.
   */
  scaleMax?: number;
  /**
   * Base additive material palette offset applied to copies of this variant.
   */
  materialOffset?: number;
};

export type WorldScheduleExpectation = "Submitted" | "Refused";

export type WorldScheduleInstance = {
  /**
   * The instance's name — a single safe path segment, the name a row's World addresses and the name its export file carries. boot is reserved for the world this process booted with.
   */
  name: string;
  /**
   * The sibling world document's name, resolved beside the document that declares it (WorldDocumentPaths).
   */
  document: string;
};

export type WorldScheduleRow = {
  /**
   * The completed-tick coordinate — the same coordinate Ticks arms at — this command is submitted at. Submission is what the coordinate pins: an Immediate-routed verb runs inline in that submission; a Simulation-routed verb folds into the next tick's snapshot and applies during Tick + 1, as a live console line does. Tick 0 is refused — no step has completed there.
   */
  tick: number;
  /**
   * The acting identity, spelled as the engine's own principal label (Describe): seat1..seat4, parsed by TryParse so the seat ceiling here is the one the wire codec enforces. Every other label is refused, console included: the console principal is trusted at every gate (Puck.World.Server.WorldGrants.IsTrusted), so a step acting as it proves nothing about authority. The power a scheduled step needs is authored in the document's own grants.
   */
  principal: string;
  /**
   * The command line, verbatim: non-empty, one line, not a # comment, and opening with a verb WorldScheduleCommands admits. Argument shapes are not checked here — this project holds no command registry — so a malformed argument becomes a recorded refusal at its tick rather than a boot failure.
   */
  command: string;
  /**
   * What the ingress must answer for this row. Any other recorded outcome fails the world by name: a step whose outcome nobody declared is a step nobody measured.
   */
  expect?: WorldScheduleExpectation;
  /**
   * Text the recorded refusal detail must contain, or null to accept any refusal. Legitimate only beside Refused.
   */
  refusal?: string | null;
  /**
   * The armed instance this row is submitted into, named by its Name, or null for the world this process booted with. A name no Instances entry declares is refused at validation.
   */
  world?: string | null;
};

export type WorldScheduleSection = {
  /**
   * How many ticks the world keeps stepping past the last scheduled command's tick before the export is written: the settle margin a Simulation-routed command's apply, the mutation drain, and the rules reading its result need. At least 1 — a zero margin would export at the same tick the last command was submitted, before it could have applied. There is no ceiling: a scenario over a long simulated arc (hours of a melt at the world's rate) runs its whole grid as this margin.
   */
  settleTicks: number;
  /**
   * The scheduled commands, ascending by tick. Rows may share a tick; they are then submitted in declaration order, which is the whole ordering contract. Capacity MaxRows. May be empty: a world whose expectations are decided by its rules alone still wants the export.
   */
  rows: (WorldScheduleRow | null)[];
  /**
   * The sibling worlds this run starts beside the booted one, in declaration order. Empty for a run over one world. Capacity MaxInstances.
   */
  instances?: (WorldScheduleInstance | null)[] | null;
};

export type WorldScopedReplay = {
  /**
   * The scope's identity.
   */
  name: string;
  /**
   * Complete document rows owned by the scope, including its input mailboxes.
   */
  rows: (string | null)[];
  /**
   * Stable body ordinals owned by the scope.
   */
  bodies: number[];
  /**
   * The principals whose addressed inputs this scope records.
   */
  seats: Principal[];
  /**
   * An Int row with request, status, cursor and completed cells, outside the scope.
   */
  control: string;
  /**
   * The recorded span, including time for the final input to settle.
   */
  durationTicks: number;
  /**
   * Inputs, in tick order, applied through the ordinary grant-checked mutation door.
   */
  inputs: (WorldScopedReplayInput | null)[];
};

export type WorldScopedReplayCell = {
  row: string;
  key: string;
  value: number;
};

export type WorldScopedReplayInput = {
  tick: number;
  principal: Principal;
  cells: (WorldScopedReplayCell | null)[];
};

export type WorldScreen = {
  /**
   * The screen's identity (0..MaxScreenIdentities−1), unique in the world, which this slab declares — the key the source/light providers bind under. A world declares any number of screens; a presentation holds a slot only for those resident at once.
   */
  index: number;
  /**
   * The front face's world-space center (the sampled surface origin); the geometry center sits one HalfDepth behind it along the face normal.
   */
  origin: DocumentVector3;
  /**
   * The unit world axis the sampled U increases along (the slab's local +X in world space). Must be orthogonal to Up: the client derives the slab's orientation and UV frame from the pair while the server's collider projects the half-extents onto it, so a skewed pair would render and collide as different solids.
   */
  right: DocumentVector3;
  /**
   * The unit world axis the sampled V increases against — V = 0 at the top (the slab's local +Y in world space).
   */
  up: DocumentVector3;
  /**
   * The face half-width (the slab's local X half-extent).
   */
  halfWidth: number;
  /**
   * The face half-height (the slab's local Y half-extent).
   */
  halfHeight: number;
  /**
   * The slab's local Z half-extent (its thickness behind the face).
   */
  halfDepth: number;
  /**
   * The corner-rounding radius.
   */
  round: number;
  /**
   * The signal the lit face carries.
   */
  source: WorldScreenSource;
  /**
   * The engage-route policy.
   */
  route: WorldScreenRoute;
  /**
   * The screen slab's solidity facet (a box collider derived from the slab's oriented frame + Margin by Server.WorldColliderSet), or null for a decorative screen. Omitted from the wire when null.
   */
  solid?: WorldSolid | null;
  /**
   * The per-screen source magazine (the cycle primitive), or null for a screen with no magazine — nothing to cycle. Omitted from the wire when null — the whole-row UpsertScreen carries it for free, so no new mutation kind is needed.
   */
  magazine?: WorldScreenMagazine | null;
  /**
   * How the face samples its source's image: Nearest, the default, keeps each source pixel crisp, as an emulator or a pixel-art source wants; Linear blends between source pixels, as a camera or a desktop capture wants. The screen's mapping carries it, and a hit maps to the same source pixel under either. Omitted from the wire when Nearest.
   */
  filter?: GpuSamplerFilter;
  /**
   * The display's peak luminance, in nits: a white picture shows at it, and the light the picture casts into the room scales with it. A CRT television shows about 100 to 200, a handheld's unlit panel far less, a desktop monitor about 250. In (0, SdfScreenEmission.MaxLuminance]; absent is SdfScreenEmission.DefaultLuminance. A screen whose source is a window onto another world shows that world's own luminance whatever this says.
   */
  luminance?: number | null;
  /**
   * The body that carries the screen's picture while it holds the device (see WorldScreenCarry), or null for a screen that stays where it is authored. A placement-carried screen's frame here is where its surface rests while nobody holds it; it draws no slab there. Omitted from the wire when null.
   */
  carry?: WorldScreenCarry | null;
  /**
   * The id of the screen material (WorldScreenMaterial, the document's screenMaterials) the face draws its picture through, or null for none: the picture as its source made it, filling the face. Refused on a window, which is an opening rather than a display. Omitted from the wire when null.
   */
  material?: string | null;
  /**
   * The placement whose presentation includes this row, independent of its coordinates.
   */
  presentationFrame?: string | null;
  /**
   * The placement whose coordinates the screen occupies.
   */
  parent?: string | null;
  /**
   * The share, in [0, 1], of the viewing eye's adaptation the display's picture follows: zero shows a white picture at Luminance under every exposure, so a dark scene's exposure blows it out as a camera does; one shows it at display white whatever the exposure, so the display reads the same by day and by night. The light the picture casts follows the same share, so it keeps its proportion to the picture. Absent is zero. A screen whose source is a window onto another world ignores it. Omitted from the wire when null.
   */
  adaptation?: number | null;
  /**
   * The screen's stable name, unique among the document's screens (IsName), or null for an unnamed screen. A grant names a screen by it (screen:<name>), which holds whatever Index a composition gives the screen, so a module that declares screens can hand its importers the subjects their visitors need. Omitted from the wire when null.
   */
  name?: string | null;
};

export type WorldScreenCarry = {
  /**
   * The name of the ungrouped box in the anchor's creation that shows the picture.
   */
  shape: string;
  /**
   * The look row whose wearer carries the picture; a creation look. null for a placement-carried screen. Omitted from the wire when null.
   */
  look?: string | null;
  /**
   * The look's Poses frame that holds while the body carries it, or null for a box the look always carries; authored only with Look. Omitted from the wire when null.
   */
  pose?: string | null;
  /**
   * The attached placement rows that carry the picture, in order of precedence, or null for a look-carried screen. Omitted from the wire when null.
   */
  placements?: (string | null)[] | null;
  /**
   * The name of a Cameras row whose rig frames the body holding the device, or null for none (a seat engaged on the carried screen then starts on the framed picture, as at any device). The rig runs against an anchor at the picture's front face whose axes are the picture's: +X its right, +Y its up and +Z its normal, toward the body looking at it (offset and lookAt without worldAxes read in those axes).
   */
  camera?: string | null;
  /**
   * Which of the box's faces shows the picture: its front (-Z, a held device's glass, which the body holding it looks at) or its back (+Z, a worn device's glass, which faces out of the body that wears it). Omitted from the wire at its default, Front.
   */
  face?: WorldScreenCarryFace;
};

export type WorldScreenCarryFace = "Front" | "Back";

export type WorldScreenDisplay = {
  /**
   * The matte colour around the framed picture, as #RRGGBB, or null for black.
   */
  fill?: string | null;
};

export type WorldScreenEngagementFrame = "Room" | "Picture" | "Held";

export type WorldScreenMagazine = {
  /**
   * The ordered source list (at least one entry).
   */
  entries: (WorldScreenSource | null)[];
  /**
   * The 0-based entry the selector starts on (what screen.select advances from), not what the screen boots showing — a screen always wakes on its declared Source (the one-live-console ceiling depends on this). Live selection drifts from this and is folded back by world.save (see Puck.World.Server.WorldSessionCapture).
   */
  selected?: number;
  /**
   * Whether advancing past the last entry returns to the first; when false the selector clamps at both ends.
   */
  wrap?: boolean;
};

export type WorldScreenMaterial = {
  /**
   * The id screens and faces name the material by; unique among the document's materials.
   */
  id: string;
  /**
   * How dark the gap between source rows draws, in [0, 1]: one source row a cosine period.
   */
  scanlines?: number;
  /**
   * How strong the red, green and blue stripes across each source column draw, in [0, 1].
   */
  subpixelStripes?: number;
  /**
   * How much the face darkens toward its corners, in [0, 1].
   */
  vignette?: number;
  /**
   * How bright the glass's rim glint at grazing view angles adds, in [0, 1].
   */
  glint?: number;
  /**
   * How tightly the glint hugs grazing angles: the exponent of one minus the view cosine, positive.
   */
  glintPower?: number;
  /**
   * The face's corner rounding, as a fraction of the face, in [0, 0.5).
   */
  cornerRadius?: number;
  /**
   * The width over which the face's edge fades to black, as a fraction of the face, in [0, 0.5).
   */
  edgeSoftness?: number;
};

export type WorldScreenPadPointer = {
  /**
   * The pointer's speed at full deflection before any boost, in heights of the framed picture per second. Positive.
   */
  speed: number;
  /**
   * The exponent the deflection's length is raised to; 1 is a linear response. At least 1.
   */
  curve?: number;
  /**
   * The speed's multiplier once a deflection has been held for RampSeconds, rising linearly from 1 while it is held and back to 1 once the stick rests. At least 1.
   */
  boost?: number;
  /**
   * How long a held deflection takes to reach Boost; 0 applies it at once. Non-negative.
   */
  rampSeconds?: number;
  /**
   * The wheel's speed at full deflection of the scrolling stick, in wheel notches per second, its deflection raised to Curve too. Non-negative; 0 scrolls nothing.
   */
  scrollSpeed?: number;
};

/**
 * How a Session face's destination render projects onto the face — an ordinary head-on camera image, or a WINDOW whose image shears with the viewer's own eye so the destination scene parallaxes against the aperture the way a real opening would.
 */
export type WorldScreenProjection = "Camera" | "Window";

export type WorldScreenResolution = unknown;

export type WorldScreenRoute = {
  /**
   * Whether a player may engage this screen.
   */
  engageable?: boolean;
  /**
   * The world-unit radius a player must be inside to engage (meaningful only when Engageable). Validated finite and non-negative.
   */
  engageRadius?: number;
  /**
   * When set, engaging the screen first boots the selected magazine entry (the "walk over, press the button, the screen lights" gesture), so the interaction is one act rather than an insert then an engage.
   */
  autoInsert?: boolean;
  /**
   * Channel for advancing the magazine selector.
   */
  cycleChannel?: string | null;
  /**
   * The declared channel names an application onto this screen reaches — a masked-out channel keeps flowing to the source body's own pose (when the own-body application is retained) but never reaches this screen. null (the default) reaches every declared channel. Omitted from the wire when null.
   */
  channels?: (string | null)[] | null;
  /**
   * The Name whose Pad map an application onto this screen uses. A missing or empty map forwards no pad input. Omitted from the wire when null.
   */
  kit?: string | null;
  /**
   * Where a pointer hit on the screen's source goes: Presentation for hover and highlight, or Simulation for a pointer ray mapped in fixed point from this row, which a $pointer: rule read sees and which aims the screen machine's light gun for a seat applied to the screen (WorldScreenMappings). Passthrough is refused by name: host passthrough exists only for a source the local user opened on their own machine, and a world document can never create one or send it input. null (the default) is Presentation. Omitted from the wire when null.
   */
  input?: SourceDestination | null;
  /**
   * The machine input ports, by the provider's port names (controls, controls-2), that seats engaged on this screen drive, one seat a port: the first seat to engage takes the first port no other seat on the screen holds, the next the next, and leaving frees the port. Once every port is held the context button offers the screen to no one, and an engage by name shares the first port (the cabinet's merged pad). The machine's ports the list leaves out hold neutral input unless another screen routes to them. null (the default) resolves only a machine with a sole input port, which seats one player through the context button and merges every engage by name onto that port; a screen showing a machine with several is refused by name until its route names them. Omitted from the wire when null.
   */
  ports?: (string | null)[] | null;
  /**
   * How the window shows this screen to a seat engaged on it once its camera has framed the picture: what surrounds the matte (WorldScreenDisplay). null (the default) is Neutral: a black matte. Omitted from the wire when null.
   */
  display?: WorldScreenDisplay | null;
  /**
   * How a local pad's sticks drive the pointer over this screen's framed picture while a seat engaged on it frames a window capture (WorldScreenPadPointer). Only an engageable screen showing a window capture may author it. null (the default) moves and scrolls nothing from a stick; a pad's buttons still click and press keys. Omitted from the wire when null.
   */
  padPointer?: WorldScreenPadPointer | null;
  /**
   * The named rectangles of the face a Simulation screen's pointer read hit-tests (WorldPointerRegion), or null for none. Only a Simulation route may author them. Omitted from the wire when null.
   */
  regions?: (WorldPointerRegion | null)[] | null;
  /**
   * Optional input edges for composing and releasing this route.
   */
  interaction?: WorldRouteInteraction | null;
  /**
   * Metric for measuring the route's reach.
   */
  distance?: WorldRouteDistance | null;
  /**
   * Whether a carried screen is usable only by its current holder.
   */
  holderOnly?: boolean;
  /**
   * The initial view followed by the views selected by successive frame commands. Omission keeps the room view.
   */
  frames?: WorldScreenEngagementFrame[] | null;
};

/**
 * The signal carried by a WorldScreen's lit face. A source declares which provider feeds a slot; the engine resolves and samples it. The $type string is the JSON discriminator; a new source kind is a new derived record plus its JsonDerivedTypeAttribute line.
 */
export type WorldScreenSource = WorldScreenSourceNone | WorldScreenSourceMachine | WorldScreenSourceProducer | WorldScreenSourceView | WorldScreenSourceSession | WorldScreenSourceText | WorldScreenSourceProbe | null;

/**
 * A named machine output. The source is a consumer reference only: the named machine is prepared, advanced, and retired by the world's machine host independently of every display that samples it.
 */
export type WorldScreenSourceMachine = {
  $type?: "machine";
  /**
   * The declared Name instance.
   */
  instance: string;
  /**
   * The provider video output name exposed by that instance.
   */
  output: string;
};

/**
 * No provider is bound — the engine shades the slot as dark glass, lit faintly by the sun.
 */
export type WorldScreenSourceNone = {
  $type?: "none";
};

/**
 * A declared probe's texture output — the frame a kind that declares an output writes each cycle (a relit camera frame, a mask), published like a camera feed. The probe must be a probes row of this document; whether its kind writes a texture is checked at boot against the kind's manifest.
 */
export type WorldScreenSourceProbe = {
  $type?: "probe";
  /**
   * The probes[].id whose output this slot shows.
   */
  id: string;
};

/**
 * An image a registered producer makes, such as the test pattern, a QR code, a camera or a desktop capture, named by the producer's id rather than by a document kind, so a new producer needs no change here. The producer binds Settings through its own settings shape and refuses a member it does not declare, by name; WorldImageProducerSettings holds the shapes of the producers the engine ships, and WorldImageProducerVocabulary holds every registered producer's shape. Two producer sources are equal when their ids and settings are, member for member.
 */
export type WorldScreenSourceProducer = {
  $type?: "producer";
  /**
   * The registered producer's id.
   */
  id: string;
  /**
   * The producer's settings object, or null for its defaults. Omitted from the wire when null.
   */
  settings?: IReadOnlyDictionaryStringJsonElement | null;
};

/**
 * A live rendered view of another world, resolved through a destinations row (docs/architecture/worlds.md, "Observation and display"). The face/screen resolves the same resolver-owned identity a portal crossing at the same door would land in (WorldSessionResolver), attaches an observation lease to the resolved instance's server, and mirrors just enough of its delivered definition/snapshots to render its static authored geometry through CameraName (or the destination's default projection). It never re-derives durability/scope/generation itself — those are the destination row's own facts.
 */
export type WorldScreenSourceSession = {
  $type?: "session";
  /**
   * The Name this face/screen observes. Must resolve to a declared destinations row — an undeclared name refuses at boot (validated, like a portal facet's own destination).
   */
  destination: string;
  /**
   * The destination's own placeable-camera name to render through, or null for its default projection (its first declared camera, else a fixed overview derived from its spawn points). Wire name camera. Validated only as non-empty when present at author time — the destination's own definition is not joined at boot (references assert naming intent, not reachability), so an unknown camera name is refused loudly at bind time instead, once the destination is actually resolved, falling back to the default projection rather than refusing the whole bind. Ignored under Window (see Projection).
   */
  camera?: string | null;
  /**
   * How the destination render projects onto this face (see WorldScreenProjection). Default Camera — unauthored worlds and every session facet authored before this member existed render byte-identically. Optional and trailing (the same widen-without-moving-existing-members shape CameraName itself already follows). Window requires this same face's Portal to author Mapped with a Counterpart — refused by name otherwise (see WorldDefinitionValidator); a top-level screens row or magazine entry carries no face to pair with, so window is refused there unconditionally.
   */
  projection?: WorldScreenProjection;
  /**
   * The offscreen target's [width, height] in pixels, or null for the default 160x144 panel (Puck.World.Client.WorldViewInstances.DefaultSessionWidth x DefaultSessionHeight). Each axis is validated within 1..WorldDefinitionValidator.MaxSurfaceDimension. Refused under Window, which renders at the extent its glass covers on screen. Omitted from the wire when null.
   */
  resolution?: WorldScreenResolution | null;
  /**
   * The colour the face shows, as #RRGGBB, whenever it has no view of its destination to draw: when the screen is as many screens deep as the presentation nests (views.nestingDepth), so two portals facing each other end on it, and while the destination refuses the session (world.screens names why); or null for black. Omitted from the wire when null.
   */
  fallback?: string | null;
  /**
   * The opening's authored refraction and contact-ring style (WorldOpeningRipple). Presentation only (the shading reads the contacts and clock; nothing in the simulation depends on it). Requires Window. Absent disables rippling.
   */
  ripple?: WorldOpeningRipple | null;
  /**
   * How far this surface's attention reaches (WorldSessionAttention): what the destination's host reads when it decides whether the destination steps. Absent watches the destination at any distance. Omitted from the wire when null.
   */
  attention?: WorldSessionAttention | null;
  /**
   * The share, in [0, 1], of its own exposure the opening carries: zero shows the physical unadapted radiance beyond the glass under the viewer's exposure, one shows the destination at its own exposure. Requires Window. Absent is zero.
   */
  windowAdaptation?: number;
  /**
   * The display pixels, finite and positive, under which the glass draws its destination's far product (the destination's render.farProduct) instead of the destination itself, so a window seen small from afar holds no residency of the world it shows. It is measured as the height the whole glass spans from the viewer's eye, and the window draws the world itself again once the glass spans this many pixels. Requires Window. Absent never draws the far product. Omitted from the wire when null.
   */
  farProductBelow?: number | null;
};

/**
 * Authored reading text on the screen face, rendered through the engine's glyph-decal tier (Puck.SdfVm.SdfWorldTables.SetScreenDecal): a fixed monospace cell grid sampled from the world's packed font atlas at shade time — the dense-text sibling of a creation's textRuns, which stamp marched Glyph geometry. Signs, plaques, books, and monitors author this; short sculptural lettering stays a text run. Requires the world to declare a text font catalog (Text); the decal bypasses the screen image pipeline, so no image source competes with it on the slot.
 */
export type WorldScreenSourceText = {
  $type?: "text";
  /**
   * The text rows, top-down; each row maps onto one grid row of cells (row-major, one scalar per cell — no kerning or shaping on this tier). State placeholders follow {state.<row>[.<key>][.$target]}; {{ and }} escape literal braces. Rows must be declared Int, Fixed, Bool or Text; an absent cell displays empty. Expanded lines clip to the grid.
   */
  lines: StringList;
  /**
   * The text catalog font name; null selects the catalog's default font.
   */
  font?: string | null;
  /**
   * The cell grid's column count, or null to fit the widest line. The grid (columns x rows) is capped by the engine's per-screen decal cell budget; inferred columns stop at that budget, including when a live placeholder grows (Puck.SignedDistance.SdfScreenDecalLayout.MaxScreenDecalCells).
   */
  columns?: number | null;
  /**
   * The cell grid's row count, or null to fit the line count.
   */
  rows?: number | null;
  /**
   * The letter color as #RRGGBB, or null for white.
   */
  foreground?: string | null;
  /**
   * The cell background color as #RRGGBB, or null for black.
   */
  background?: string | null;
};

/**
 * A named view from the presentation view stack, such as a monitor showing another camera's output.
 */
export type WorldScreenSourceView = {
  $type?: "view";
  /**
   * The registered view name this slot samples.
   */
  cameraName: string;
};

export type WorldScreenStandby = {
  /**
   * The display-linear RGB colour under full light, each component from zero to one.
   */
  color: DocumentVector3;
  /**
   * The share of that colour modulated by the primary light's directional visibility.
   */
  keyShare?: number;
};

export type WorldSearchChance = {
  /**
   * The keyed integer row a chosen outcome writes.
   */
  row: string;
  /**
   * Negamax: the absolute ply (0 = root) whose move choice is replaced, 0..depth-1. Tree: the 1-based playout ply the chance draw replaces.
   */
  atDepth: number;
  /**
   * How many draws from Row's generator are summed into a single-cell chance row through GeneratingFunction (default 1: bake each cell's cross product as-is; greater than 1: collapse the sum distribution of Draws draws into one cell's exact weighted outcomes).
   */
  draws?: number;
};

export type WorldSearchMove = {
  /**
   * The offsets along the topology's own axes (CompiledTopology.TryOffset): [dx, dz] on a grid or ring, [dq, dr] on a hex, plus a third layer step on a box. At least one, none all zero.
   */
  offsets: (Int32List | null)[];
  /**
   * The token codes the pattern applies to; absent or empty, every token.
   */
  codes?: number[] | null;
  /**
   * The turn slot value the pattern applies on; absent, every turn.
   */
  turn?: number | null;
  /**
   * How many times each offset repeats: 1 (the default) for a leaper's one step, more for a short slide, and 0 to slide to the board's edge.
   */
  range?: number;
};

export type WorldSearchRow = {
  /**
   * The stable job name.
   */
  name: string;
  /**
   * The keyed integer row whose cells are the tokens and whose values are the board cells they stand on; a value that is no cell is a token off the board, which the job leaves alone.
   */
  tokens: string;
  /**
   * The board row over the topology the token values index; absent for a job over Zones.
   */
  board?: string | null;
  /**
   * For a job over piles: the ordered zones (keysOf rows with ordered, all over the token domain Tokens names) whose ordinals are the job's cells — a token's cell is the zone it stands in, legal masks and best.to name zones, and the one shape is transfer. Exactly one of Board and Zones is authored.
   */
  zones?: (string | null)[] | null;
  /**
   * The slot row whose change marks an accepted relocation; absent, the tabletop board binding anchoring Board supplies it.
   */
  turn?: string | null;
  /**
   * The slot row the rules judge a relocation into; absent, the same board binding supplies it.
   */
  verdict?: string | null;
  /**
   * The candidate shapes the walk enumerates, in declared order, ahead of token and target or direction. Omission or an empty list yields no candidates.
   */
  shapes?: (WorldSearchShape | null)[] | null;
  /**
   * An integer row keyed by the tokens receiving, per token, the mask of cells it may relocate to; requires a board of at most 64 cells.
   */
  legal?: string | null;
  /**
   * An integer board row over the same topology as Board receiving, at 1, the cells Held's named token may reach and, at its own empty value, every other cell; unlike Legal, works for a board of any size. Authored together with Held.
   */
  reach?: string | null;
  /**
   * An integer slot row naming the token whose accepted destinations are painted into Reach — its own ordinal in Tokens's cell order. A value out of range paints nothing.
   */
  held?: string | null;
  /**
   * An integer row keyed by the tokens receiving, per token, how many candidates it accepted; unlike Legal, works for a board of any size.
   */
  counts?: string | null;
  /**
   * The relocations judged per tick, at most what the job's step allowance admits; absent derives that.
   */
  nodes?: number | null;
  /**
   * How many plies the job searches ahead; the depth-one walk this section always ran. A depth past one asks what the position is worth after the ply, not merely whether it is legal, and requires Score.
   */
  depth?: number;
  /**
   * A value expression, stored as its program like every other expression a world document holds, evaluated over the frame after a ply from the perspective of the side that made it; iterative-deepening negamax with alpha-beta compares it across plies — the two-sided, zero-sum reading of what a ply is worth. Exactly one of this and Scores is authored when a score is needed; required when Depth exceeds one, or Best is authored, and refused with MonteCarlo unauthored alongside it.
   */
  score?: ExpressionProgramNonNullable2;
  /**
   * A keyed integer row receiving the deepest completed depth's answer: token (the mover's ordinal in Tokens), to (its destination cell), and score (the negamax value, or, with Scores authored, the root mover's own seat's value).
   */
  best?: string | null;
  /**
   * How plies are compared by the score: Negamax to the depth cap, or MonteCarlo, which reads the score where no candidate is accepted or at the cap.
   */
  method?: SearchMethod;
  /**
   * How many tree iterations a MonteCarlo job runs before it lands.
   */
  iterations?: number;
  /**
   * The job's chance node, or null for a job with none.
   */
  chance?: WorldSearchChance | null;
  /**
   * A keyed integer row, one cell per seat in Turn's own ordinal order, holding each seat's own current score — the n-seat reading of what a ply is worth: a level maximizes the mover seat's own entry rather than negating the reply, so no seat's gain is assumed to be another's loss (max-n). Exactly one of this and Score is authored when a score is needed; refused with MonteCarlo, whose outcome backprop alternates sign along the path.
   */
  scores?: string | null;
  /**
   * Optional integer slot; zero suspends candidate work.
   */
  enabled?: string | null;
  /**
   * Optional integer slot copied to best.revision with the completed answer.
   */
  revision?: string | null;
  /**
   * The one family index the job's judge binds every sweep over a row family to, for a job over one member of a set of rules (a game station's own game among a room of stations), or null for every member: its candidates judge that member's bindings alone, and a row only another member's bindings reach is no input of the job, so a move at another member never restarts it.
   */
  member?: number | null;
};

export type WorldSearchSection = {
  /**
   * The declared jobs.
   */
  jobs?: (WorldSearchRow | null)[] | null;
};

export type WorldSearchShape = WorldSearchShapeRelocate | WorldSearchShapeDrop | WorldSearchShapeJump | WorldSearchShapeTandem | WorldSearchShapePromote | WorldSearchShapeTransferred | null;

export type WorldSearchShapeDrop = {
  $type?: "drop";
};

export type WorldSearchShapeJump = {
  $type?: "jump";
  /**
   * The directions tried, in the topology's own vocabulary (CompiledTopology.Direction). The single-element list ["any"] tries every direction the topology declares.
   */
  over: (string | null)[];
  /**
   * How many hops one candidate may chain.
   */
  maxHops?: number;
  /**
   * Whether each hop evicts the tokens it passes over.
   */
  displace?: boolean;
};

export type WorldSearchShapePromote = {
  $type?: "promote";
  /**
   * An integer row keyed by the tokens holding each token's code.
   */
  codes: string;
  /**
   * The codes a token may take, at most MaxPromotions.
   */
  to: number[];
  /**
   * Whether the tokens standing on the target leave the board.
   */
  displace?: boolean;
};

export type WorldSearchShapeRelocate = {
  $type?: "relocate";
  /**
   * Whether the token standing on the target leaves the board.
   */
  displace?: boolean;
  /**
   * An integer row keyed by the tokens holding each token's code, which a pattern naming codes reads; required when one does.
   */
  codes?: string | null;
  /**
   * The move patterns that narrow the targets tried; absent, every other cell is tried.
   */
  moves?: (WorldSearchMove | null)[] | null;
};

export type WorldSearchShapeTandem = {
  $type?: "tandem";
  /**
   * The companion token's cell key in Tokens.
   */
  with: string;
};

export type WorldSearchShapeTransferred = {
  $type?: "transfer";
  /**
   * Which end of its zone a token must stand at to move: Last (default, the top of the pile) or First.
   */
  selector?: ZoneSelector;
  /**
   * Whether the token lands first in the destination rather than last.
   */
  insertFirst?: boolean;
};

export type WorldSeatCameraFeel = {
  /**
   * The yaw response in radians per pixel of raw pointer motion along the X axis.
   */
  yawSensitivity: number;
  /**
   * The pitch response in radians per pixel of raw pointer motion along the Y axis.
   */
  pitchSensitivity: number;
  /**
   * Whether the final semantic yaw response (pointer, stick, and gyro) is inverted.
   */
  invertYaw: boolean;
  /**
   * Whether the final semantic pitch response (pointer, stick, and gyro) is inverted.
   */
  invertPitch: boolean;
  /**
   * The look stick's yaw/pitch rate in radians per second at full deflection.
   */
  stickLookRate: number;
  /**
   * The optional full-axis gyro projection. Absent resolves to None.
   */
  gyro?: WorldSeatGyro | null;
  /**
   * The player's automatic pull-in choice; null inherits the author's default.
   */
  autoFirstPerson?: boolean | null;
};

export type WorldSeatFaceFrame = "Camera" | "Body";

export type WorldSeatFollow = {
  /**
   * The exponential rate (per second) the camera yaw closes on the heading — about 63% of the remaining angle per 1/rate seconds; larger is a stiffer follow.
   */
  rate: number;
  /**
   * Whether the follow also runs while the body has no movement input. false (the default) is the classic feel: after a free-look the camera stays where you left it until you move.
   */
  whileIdle?: boolean;
};

export type WorldSeatFraming = {
  /**
   * The row's stable id, unique within the section; the camera read-back names the held row by it.
   */
  id: string;
  /**
   * The camera program the seat's camera eases to: a name in the document's program table (views.programs, a cameras[].rig). Its anchor's reference subject is the seat's body, and a binding keyed $body in any of its operands reads the seat's body, as the row's condition does.
   */
  program: string;
  /**
   * The row holds while this is positive. A binding keyed $body reads the cell of the seat's own body, so the row frames only the seats that satisfy it.
   */
  when: BindableScalar;
  /**
   * The framing's near-plane distance from its eye, in world units, so nothing nearer draws (a seated avatar between the eye and what it frames); zero keeps the camera's own. Non-negative.
   */
  near?: number;
  /**
   * Whether the seat's live look turns the row's program, as it turns a camera mode's: its orbits add the look to their angles and a look-at with no subject looks where the seat looks, so a player aims the framing (a first-person view the player runs about in). false, the default, holds the program at its authored angles.
   */
  look?: boolean;
  /**
   * The radius, in world units, about the root of the body the program's anchor names (an entity subject) within which that body fades from the seat's view as the camera's eye nears it: solid from twice the radius out, gone at the radius. A camera that eases onto another body's own eye passes through that body dissolved, never cut open by the near plane. While the camera eases onto the row from beyond three times the radius, its look holds on that body, so the camera flies into it with it in frame and takes up the program's own look as it passes inside. Zero, the default, fades nothing and eases the look straight onto the program's. Non-negative.
   */
  hideRadius?: number;
  /**
   * Whether the seat's camera cuts straight back to its own, with its own look, when the row stops holding: for a framing that ends far from the seat (a tour that finishes across the world), whose ease back would carry the eye along the straight line between them through whatever stands in between. false, the default, eases back on the response the row eased in on, keeping the framing's last look.
   */
  cutBack?: boolean;
};

export type WorldSeatGyro = {
  /**
   * The dimensionless multiplier applied after projection.
   */
  scale?: number;
  /**
   * Gets the independent X/Y/Z dead zones in radians per second; zero where none is authored.
   */
  deadZone?: [number, number, number];
  /**
   * Whether the physical X angular-velocity axis is inverted before projection.
   */
  invertX?: boolean;
  /**
   * Whether the physical Y angular-velocity axis is inverted before projection.
   */
  invertY?: boolean;
  /**
   * Whether the physical Z angular-velocity axis is inverted before projection.
   */
  invertZ?: boolean;
  /**
   * Gets the X/Y/Z projection weights producing semantic look-right angular velocity; zero where none is authored.
   */
  yaw?: [number, number, number];
  /**
   * Gets the X/Y/Z projection weights producing semantic look-up angular velocity; zero where none is authored.
   */
  pitch?: [number, number, number];
};

export type WorldSeatJump = "Keep" | "Recenter";

export type WorldSeatModeFamily = {
  /**
   * The family's stable name. Must not collide with a built-in family name (roster, engagement, layout) or the reserved state: prefix.
   */
  name: string;
  /**
   * The state a seat publishes before any player.mode flip — one of States.
   */
  defaultState: string;
  /**
   * Gets the family's admitted states. The absence-coalesce lives in the accessor for the same reason Elements's does.
   */
  states: (WorldSeatModeState | null)[];
};

export type WorldSeatModeState = {
  /**
   * The state's stable name — the token player.mode <family> <state> takes and the value WorldContextFamilies context rows key on.
   */
  name: string;
  /**
   * Inhabited placements this state possesses, indexed by local seat slot. A missing entry leaves that seat's route unchanged.
   */
  possess?: (string | null)[] | null;
  /**
   * Optional named view program selected by the state.
   */
  camera?: string | null;
};

export type WorldSeatProgram = {
  /**
   * The program's name, unique within the document, which a route names.
   */
  name: string;
  /**
   * The operations, evaluated in order each tick; each drives the input sources it names.
   */
  operations: (WorldSeatProgramOp | null)[];
};

export type WorldSeatProgramOp = WorldSeatProgramOpMove | WorldSeatProgramOpTurn | WorldSeatProgramOpHold | WorldSeatProgramOpPulse | WorldSeatProgramOpTap | WorldSeatProgramOpRise | null;

export type WorldSeatProgramOpHold = {
  $type?: "hold";
  /**
   * The button source.
   */
  source: string;
  /**
   * The paces, the route's own words, the button is held through.
   */
  paces: (string | null)[];
  driven?: string | null;
};

export type WorldSeatProgramOpMove = {
  $type?: "move";
  /**
   * The stick source.
   */
  source: string;
  /**
   * The deceleration, in m/s², the slowing plans for.
   */
  brake: number;
  /**
   * The speed, in m/s, a sharp corner is taken at.
   */
  cornerSpeed: number;
  /**
   * The turn, in degrees, from which a corner is sharp.
   */
  cornerDegrees: number;
  /**
   * The least deflection the stick keeps while the body is still short of its point.
   */
  least?: number;
  driven?: string | null;
};

export type WorldSeatProgramOpPulse = {
  $type?: "pulse";
  /**
   * The button source.
   */
  source: string;
  /**
   * The paces the button is tapped through.
   */
  paces: (string | null)[];
  /**
   * The time from one tap to the next.
   */
  periodSeconds: number;
  driven?: string | null;
};

export type WorldSeatProgramOpRise = {
  $type?: "rise";
  /**
   * The button source.
   */
  source: string;
  /**
   * Which way the button carries the body.
   */
  toward: WorldSeatRiseDirection;
  /**
   * The height, in metres, inside which the button is let go. A landing (Lands) has none: its point is the ground, and the body comes down onto it.
   */
  band: number;
  /**
   * The deceleration, in metres per second squared, the body is taken to coast at once the button is let go: the button is let go early enough to stop at the band's edge from the speed the body was delivered at.
   */
  brake: number;
  driven?: string | null;
};

export type WorldSeatProgramOpTap = {
  $type?: "tap";
  /**
   * The action, the route's own word, this button answers.
   */
  action: string;
  /**
   * The button source.
   */
  source: string;
  driven?: string | null;
};

export type WorldSeatProgramOpTurn = {
  $type?: "turn";
  /**
   * The stick source.
   */
  source: string;
  /**
   * The fraction of the remaining turn taken each tick, in (0, 1].
   */
  gain: number;
  /**
   * The turn, in degrees, inside which the stick stays centred.
   */
  deadbandDegrees?: number;
  driven?: string | null;
};

export type WorldSeatRiseDirection = "Up" | "Down";

export type WorldSeatSpawnPose = {
  /**
   * The world-space position.
   */
  position?: DocumentVector3;
  /**
   * Yaw in degrees.
   */
  yawDegrees?: number;
};

export type WorldSeatViewControl = {
  /**
   * What the camera yaw is relative to.
   */
  yawReference: WorldSeatYawReference;
  /**
   * The minimum live pitch offset in radians.
   */
  minPitch: number;
  /**
   * The maximum live pitch offset in radians.
   */
  maxPitch: number;
  /**
   * The follow camera: with no look input the camera yaw eases in behind the body's heading; any look input (a deflected look stick, a held orbit/steer) is free-look and the follow yields for as long as it lasts. Optional; absent is a still camera that goes only where look input sends it. Needs World — a body-relative yaw already rides the body.
   */
  follow?: WorldSeatFollow | null;
  /**
   * The automatic pull-in policy; absent, automatic pull-in is unavailable whatever a player or session asks.
   */
  autoFirstPerson?: WorldCameraAutoFirstPerson | null;
  /**
   * Optional authored distance limits and input step for the interactive orbit.
   */
  boom?: WorldCameraBoom | null;
  /**
   * The frame the seat's movement resolves in while its body holds a face it cannot stand on.
   */
  faceFrame?: WorldSeatFaceFrame;
  /**
   * A literal or state.<row>[.<key>] binding (a $body key reads the seat's body) that, while it reads nonzero, resolves the seat's movement in its body's heading and lets no travel turn that heading, as a held face under Body does: a body the rules keep facing a locked target then strafes round it whichever way the camera looks. null never does.
   */
  headingFrame?: BindableScalar;
  /**
   * What a third-person look does when its body jumps: a pose or teleport, or an arrival under a new authority (a door, a seam or a spawn in another world). Default Keep.
   */
  jump?: WorldSeatJump;
};

export type WorldSeatYawReference = "World" | "Body";

/**
 * A deterministic index-to-sample declaration shared by distributions, row assignment, color, and population variation. The document selects the sequence and its phase; the engine owns its exact arithmetic.
 */
export type WorldSequence = {
  /**
   * The sequence name: None, Index, Additive, R1, or R2.
   */
  name: string;
  /**
   * The signed phase added to the caller's stable index before sampling.
   */
  offset: number;
  /**
   * The turn-sized increment for Additive; zero for every other sequence.
   */
  step: number;
};

/**
 * A deterministic index-to-sample declaration shared by distributions, row assignment, color, and population variation. The document selects the sequence and its phase; the engine owns its exact arithmetic.
 */
export type WorldSequenceNullable = {
  /**
   * The sequence name: None, Index, Additive, R1, or R2.
   */
  name: string;
  /**
   * The signed phase added to the caller's stable index before sampling.
   */
  offset: number;
  /**
   * The turn-sized increment for Additive; zero for every other sequence.
   */
  step: number;
};

/**
 * How far an observing surface's attention reaches: the distances, from the surface to the nearest body a human occupies in the world that declares it, within which the destination is watched and within which it is glimpsed.
 */
export type WorldSessionAttention = {
  /**
   * The distance in metres within which the destination is Watched; absent watches at any distance.
   */
  watchedWithin?: number | null;
  /**
   * The distance in metres within which the destination is at least Glimpsed; absent glimpses at any distance. It is never less than WatchedWithin.
   */
  glimpsedWithin?: number | null;
};

export type WorldShadowMode = "always" | "auto" | "never";

export type WorldShadowOverflow = "instant" | "queue";

export type WorldShaping = {
  /**
   * The gate that must hold for this row to win, or null for the unconditional row (permitted only as the final row). The gate reuses the action-lane predicate vocabulary, admitting body-fact kinds (now/recently/all/any/not) and held (a composition channel's own live read) — never a per-body action-state predicate.
   */
  when?: ActionPredicateNullable2 | null;
  /**
   * The along facet — see WorldShapingAlong — or null for a Dynamics row.
   */
  along?: WorldShapingAlong | null;
  /**
   * The across facet — see WorldShapingAcross — selecting the drive decomposition, or null for a row that shapes the whole vector. Refused paired with Dynamics or without Along.
   */
  across?: WorldShapingAcross | null;
  /**
   * The dynamics row a second-order follower shapes velocity through instead of Along, or null (the default) for the response/drive law. Exactly one of the two is authored per row.
   */
  dynamics?: string | null;
  /**
   * The steering-authority multiplier while this row governs — the tightened drift arc's spelling, and the neutral default for every ordinary row.
   */
  turnScale?: number;
};

export type WorldShapingAcross = {
  /**
   * The lateral convergence rate (u/s²) toward zero slip while this row governs, or null to remove slip immediately.
   */
  lateral?: number | null;
};

export type WorldShapingAlong = {
  /**
   * The whole-vector engage rate (u/s²) while the commanded target exceeds the body's current magnitude, or — paired with Across — the drive's longitudinal accel rate while throttle commands more speed. null means converge immediately.
   */
  engage?: number | null;
  /**
   * The drive's sign-reversal rate (u/s²) while back-throttle opposes forward travel. null means reverse sign immediately. Refused without a paired Across.
   */
  reversalRate?: number | null;
  /**
   * The whole-vector release rate (u/s²) while the target does not exceed the current magnitude, or — paired with Across — the drive's coast rate toward rest with throttle centered, and the decay rate while over the commanded speed. null means converge immediately.
   */
  release?: number | null;
  /**
   * The backward speed (u/s) full back-throttle converges on from rest; absence forbids travelling backward. Refused whenever authored without a paired Across.
   */
  backwardSpeed?: number | null;
};

export type WorldSimulationDefaults = {
  /**
   * The simulation rate in Hz. Zero is a legal, distinct rate: a resident, non-stepping world — a static diorama the authoritative server never advances a fixed step for, though it still applies ordered submissions (mutations, session requests, connects/disconnects) through the administrative drain, so a rate-0 world can accept the very write that revives it. At rate 0, a simulation-tick duration authored as a positive value means never — not zero and not "already expired" — since there is no tick mapping for a world that never advances (see CompiledTickDuration, PopulationReconnectGraceTicks). A positive rate must be a divisor of TicksPerSecond (50400) exactly, so Puck.Maths.FixedTickConversion.PerRate always derives a whole engine-tick step width — never truncated, never remainder-carried (WorldDefinitionValidator refuses a non-divisor, naming the nearest valid rates; a negative rate is refused outright, at any magnitude). 45 and 90 Hz — Steam Deck OLED's two refresh rates — both divide 50400 exactly (1120 and 560 engine ticks per step). The engine holds no rate of its own: an authored section states its rate, and a world authoring no simulation section runs at UnauthoredSimulationRateHz — the distinct rate-0 resident world is reached only by authoring rateHz 0 by name. The derived-floor seam. This record is deliberately the one place a follow-on validation pass adds the physics floor (from body size/speed), the interactivity floor (from input latency), and the representable band; these floors are not built yet. The rigid solver already clamps authored contact frequency to RateHz * n / 8 at substep count n, supplied by collision.bodyContacts.rigidSubstepCeiling. It coincides with RateHz / 4 only at n = 2. A derived floor belongs here, beside the rate it constrains, never as a second section.
   */
  rateHz: number;
  /**
   * The least attention the world steps at (WorldAttention). Below it the host that runs the world does not step it: the world lapses, and when attention returns its clocks jump the whole lapsed span in one closed-form move before it steps again, so nothing in it ran while nobody looked and no tick is replayed. Absent is Unobserved: the world steps whoever observes it, and its state never depends on attention. A lapse is authority input, so a world that authors a higher value states that observation may decide what happens in it.
   */
  stepsAt?: WorldAttention;
  /**
   * The percent of the tick period the world's rules may take at worst on the slowest device it authors (WorldRuleTimePricing), 1 to 100. Absent is DefaultRulePercent.
   */
  rulePercent?: number | null;
};

export type WorldSkyBlend = "over" | "add" | "multiply" | "screen";

export type WorldSkyPatternShape = "checker" | "stripes" | "grid";

export type WorldSkyProjection = "equirect" | "octahedral";

export type WorldSkyTier = "low" | "medium" | "high";

export type WorldSkyVisibility = "camera" | "lighting" | "both";

export type WorldSlope = {
  /**
   * The share of its walk a body keeps travelling straight up; one (the default) keeps all of it, less slows a climb and more speeds it.
   */
  climb?: number;
  /**
   * The share of its walk a body keeps travelling straight down; one (the default) keeps all of it.
   */
  descend?: number;
};

export type WorldSocket = {
  /**
   * The socket's name, unique within its creation.
   */
  name: string;
  /**
   * The socket's point in the creation's frame, in creation units.
   */
  position: [number, number, number];
  /**
   * The socket's heading about the creation's +Y, in degrees.
   */
  yawDegrees?: number;
  /**
   * What the socket plugs in as, an author's label matched against another socket's Accepts; null for a socket that mounts on nothing.
   */
  kind?: string | null;
  /**
   * The kinds of plug the socket takes; null or empty takes none.
   */
  accepts?: (string | null)[] | null;
  /**
   * How many evenly spaced headings a module may take in the socket about +Y (4 is quarter turns); null is one, no turning.
   */
  turns?: number | null;
  /**
   * The socket's lattice of mounting points, or null for the one point.
   */
  cells?: WorldSocketCells | null;
  /**
   * Whether the authority refuses a module mounted here that would meet a body or another mounted module other than its parent and its own children.
   */
  clear?: boolean;
};

export type WorldSocketCells = {
  /**
   * The points along each axis, three counts of at least one.
   */
  count: number[];
  /**
   * The distance between neighbouring points along each axis, in creation units.
   */
  step: [number, number, number];
};

/**
 * A row's solidity facet — it participates in contact resolution using its own declared shape. Presence is the whole switch; null means decoration — the row is drawn but bodies pass through it.
 */
export type WorldSolid = {
  /**
   * The signed skin added to the shape for contact purposes. Positive fattens the collider past the drawn surface; negative lets a body sink in. Compensates the smooth-union blend.
   */
  margin?: number;
  /**
   * Body registers (state.body counters) that let a body through: a body holding any of them nonzero meets none of the row's colliders, and every other body meets them all. The authority decides it from the moving body's own registers at each of its sweeps, so a rule that writes the register (a carried key, a spell, a puzzle's reward) is the predicate. null or empty: every body meets the row.
   */
  passes?: StringListNullable | null;
  /**
   * The side the row is met from, a direction in the row's own frame, of any length: a body meets the row's colliders only while it stands clear of them on that side, its lowest point along the direction no lower than their highest, and passes through them otherwise. A platform a body jumps up through and lands on names [0, 1, 0]; a gate a body walks through one way names the way it may not go back. The authority decides it from the moving body's pose at the start of each of its steps. null: the row is met from every side.
   */
  from?: DocumentVector3;
};

/**
 * A placement-local bounded shape. Box yaw is measured about +Y; Y extents are part of the contract.
 */
export type WorldSpatialShape = {
  /**
   * The shape kind.
   */
  kind: WorldSpatialShapeKind;
  /**
   * The local shape center.
   */
  center: DocumentVector3;
  /**
   * Positive local half extents for a box; zero for a sphere.
   */
  halfExtents: DocumentVector3;
  /**
   * Positive radius for a sphere; zero for a box.
   */
  radius?: number;
  /**
   * The local box yaw, in degrees. Sphere yaw is ignored.
   */
  yawDegrees?: number;
};

/**
 * The shared shape vocabulary used by occupation, clearance, and influence volumes.
 */
export type WorldSpatialShapeKind = "Box" | "Sphere";

export type WorldSpawnPoint = {
  /**
   * The stable spawn name, unique within the definition.
   */
  id?: string;
  /**
   * The seat's spawn position: in the world, or in Parent's frame.
   */
  position?: DocumentVector3;
  /**
   * The spawn yaw about +Y, in degrees, added to Parent's yaw when it has one.
   */
  yawDegrees?: number;
  /**
   * The placement whose composed frame the pose is authored in, or null for a world-space pose. SpawnPoints hands every reader the pose resolved into the world with this member cleared, so a group of rows placed under one root placement keeps its spawn points when the root moves or turns.
   */
  parent?: string | null;
};

export type WorldSpeaker = WorldSpeakerFixed | WorldSpeakerAnchored | WorldSpeakerBed | null;

export type WorldSpeakerAnchored = {
  $type?: "anchored";
  /**
   * What the speaker rides (see WorldAnchor).
   */
  anchor: WorldAnchorNonNullable;
  /**
   * The attachment point relative to the anchor's resolved pose, in anchor-local axes.
   */
  offset: DocumentVector3;
  /**
   * The speaker's stable name — its mutation address.
   */
  name: string;
  /**
   * The feed it plays (source + channel + gain).
   */
  feed: WorldSpeakerFeed;
  /**
   * The point-attenuation policy, or null to coalesce to the WorldAudioDefaults section. Beds carry their own radii instead and leave this null.
   */
  attenuation?: WorldSpeakerAttenuation | null;
};

/**
 * A point speaker's distance-attenuation policy, or null on the row to coalesce to the WorldAudioDefaults section (DefaultSpeakerRadius/DefaultCurve).
 */
export type WorldSpeakerAttenuation = {
  /**
   * The finite audible support radius in world units — at or beyond it the emitter is culled (finite support is the cull).
   */
  radius: number;
  /**
   * The falloff curve token (CurveSmoothstep or CurveLinear), or null for the audio-defaults curve.
   */
  curve: string | null;
};

export type WorldSpeakerBed = {
  $type?: "bed";
  /**
   * The region's extent center, world space.
   */
  center: DocumentVector3;
  /**
   * The region's outer radius — the envelope's zero and the cull edge.
   */
  radius: number;
  /**
   * The full-presence inner radius; 0 shoulders the envelope from the center.
   */
  innerRadius: number;
  /**
   * The presence slew bound in seconds (null = the audio defaults' DefaultBedFadeSeconds).
   */
  fadeSeconds?: number | null;
  /**
   * The speaker's stable name — its mutation address.
   */
  name: string;
  /**
   * The feed it plays (source + channel + gain).
   */
  feed: WorldSpeakerFeed;
  /**
   * The point-attenuation policy, or null to coalesce to the WorldAudioDefaults section. Beds carry their own radii instead and leave this null.
   */
  attenuation?: WorldSpeakerAttenuation | null;
};

/**
 * A speaker's feed — what it plays: a shared source identity, a stereo channel selector, and a gain. Stereo separation is two independent speaker rows sharing one source with left/right selectors and different geometry — no group/attachment construct. Mono sources (the synth) degenerate every selector to ChannelMix.
 */
export type WorldSpeakerFeed = {
  /**
   * The shared source identity this feed taps.
   */
  source: WorldSpeakerSource;
  /**
   * The stereo channel selector — ChannelMix, ChannelLeft, or ChannelRight.
   */
  channel: string;
  /**
   * The feed gain (1 = unity), as a literal, state binding or keys on a clock, bounded by MaxLevel. Publication resolves the live value without restarting the emitter.
   */
  gain: BindableScalar;
  /**
   * The share of Gain heard while the listener stands in the open (listener.sheltered of zero), in [0, 1]. Absent is one.
   */
  open?: number;
  /**
   * The share of Gain heard while the listener stands wholly sheltered (listener.sheltered of one), in [0, 1]; between the two the share follows the listener's shelter linearly. Absent is one, so a feed that names neither plays its gain wherever the listener stands. listener.sheltered is the share of the world's shelter layer about the listener that is covered from the way a landing particle field drifts (WorldRenderParticleLanding), zero in a world with none.
   */
  sheltered?: number;
};

export type WorldSpeakerFixed = {
  $type?: "fixed";
  /**
   * The emitter position, world space.
   */
  position: DocumentVector3;
  /**
   * The speaker's stable name — its mutation address.
   */
  name: string;
  /**
   * The feed it plays (source + channel + gain).
   */
  feed: WorldSpeakerFeed;
  /**
   * The point-attenuation policy, or null to coalesce to the WorldAudioDefaults section. Beds carry their own radii instead and leave this null.
   */
  attenuation?: WorldSpeakerAttenuation | null;
};

/**
 * The signal a WorldSpeaker's feed taps — a shared source identity, never an inline payload: the runtime drains each distinct source once per mix block and every feed tapping it shares that one pull, so "stereo = two rows sharing a source" costs one drain. The $type string is the JSON discriminator, matching WorldScreenSource's convention; a new source kind is a new derived record plus its JsonDerivedTypeAttribute line.
 */
export type WorldSpeakerSource = WorldSpeakerSourceNone | WorldSpeakerSourceMachine | WorldSpeakerSourceTune | WorldSpeakerSourceSynth | null;

/**
 * A named machine audio output. The source is a consumer reference only: the named machine host owns preparation, advancement, and the single drain shared by every speaker feed that names this output.
 */
export type WorldSpeakerSourceMachine = {
  $type?: "machine";
  /**
   * The declared Name instance.
   */
  instance: string;
  /**
   * The provider audio output name exposed by that instance.
   */
  output: string;
};

/**
 * No signal is bound — honest silence (the emitter holds its place; audio.emitters reads the state).
 */
export type WorldSpeakerSourceNone = {
  $type?: "none";
};

/**
 * The world voice synth playing a patch asset (WorldPatch). Patches are mono by construction: the feed's channel selectors degenerate to mix — documented, never rejected.
 */
export type WorldSpeakerSourceSynth = {
  $type?: "synth";
  /**
   * The referenced Name (must resolve).
   */
  patchId: string;
};

/**
 * A tune asset (WorldTune) played through a headless machine host — acquired while any speaker references it, released when orphaned (a runtime derivation, never a data concept).
 */
export type WorldSpeakerSourceTune = {
  $type?: "tune";
  /**
   * The referenced Name (must resolve).
   */
  tuneId: string;
};

/**
 * Pronunciation or pause for a group of Unicode scalars. An omitted group supplies the voiced fallback.
 */
export type WorldSpeechSound = {
  characters?: string | null;
  slots?: number;
  rest?: boolean;
  firstHz?: number;
  secondHz?: number;
  onsetHz?: number;
};

export type WorldSpeechSoundList = (WorldSpeechSound | null)[];

export type WorldSpeed = {
  /**
   * Locomotion speed in world units per second — the profileless fallback a stand-in advances on (a seated player reads its live profile's speed instead, so identity.motion stays real-time).
   */
  value: number;
  /**
   * The inclusive bound a seated player's live profile speed (and the profileless Value fallback) is clamped to at seat time, or null (the default) for no bound — a feel-pinned world authors this to keep a seat's speed inside its own kit's envelope regardless of what the player's identity requests. null reproduces an unclamped resolve exactly; Min == Max pins the effective speed outright; a narrower-than-wide-open range still admits a bounded profile override.
   */
  envelope?: MotionScalarEnvelope | null;
  /**
   * The held-multiplier channel (a "boost"/"sprint"), or null for a kit with no held speed multiplier. The multiplier applies AFTER Envelope clamps the resolved value: the envelope pins the base rate, the multiplier rides on top.
   */
  held?: WorldSpeedHeld | null;
};

export type WorldSpeedHeld = {
  /**
   * The declared composition channel name read while held.
   */
  channel: string;
  /**
   * The speed multiplier while the channel reads held. Required positive.
   */
  multiplier: number;
};

export type WorldStateRow = {
  /**
   * A validated state-section row name or cell key — the base SafeName rule plus no dot anywhere, which is what makes the state.<row>.<key> HUD binding grammar unambiguous by construction: splitting a bound token on '.' can never mistake part of a row or cell name for a grammar separator, because neither can hold one. It holds no backquote either, the expression language's quote for a name, so every row and cell key can be written in an expression. A row's reserved slot key ("$value") is unaffected — '$' is neither a reserved character nor a dot, so it is already a legal CellName like any other author-chosen key, exactly the one reserved exception the substrate mints rather than authors. A generated name (GeneratedName, turn$east) is a legal CellName for the same reason; the doors an author writes through refuse it, not this type.
   */
  name: string;
  /**
   * The closed set of cell value kinds a state row declares, shared by every cell the row carries. Carries no float kind: simulation state is float-free by the determinism contract (see Fixed for how a fractional value still rides here). A counter is represented as Fixed; a timer is Int declaring min zero.
   */
  kind: "Int" | "Fixed" | "Bool" | "Text" | "Vector";
  value?: ShapeNonNullable55;
  /**
   * The row's current cells (default empty). Refused past its effective capacity, and on a duplicate key, by name — unless Evicts is set, in which case a write that would grow past capacity evicts the oldest cell instead of refusing (see Evicts). A slot-shaped row (see IsSlot) holds exactly one cell keyed SlotKey; a keyed row may hold any author-chosen keys except SlotKey itself, which is reserved for the value sugar and refused as an authored cell key.
   */
  cells?: {
    key: string;
    value: ShapeNonNullable55;
    advance?: StateAdvance;
    dynamics?: StateDynamics;
    cycle?: StateCycle;
    /**
     * Whether a cell's effective value-over-time behavior is its carrying row's own default, or an explicit opt-out — see Behavior and Resolve.
     */
    behavior?: "Inherit" | "None";
    clock?: ShapeNonNullable56;
    visibility?: StateVisibility;
    /**
     * When a stored token property was last seen and whether the latest observation still sees it.
     */
    observation?: {
      /**
       * The last observation tick.
       */
      tick: number;
      /**
       * Whether the latest explicit refresh sees this token.
       */
      visible: boolean;
    };
  }[];
  /**
   * The lower bound in the kind's raw encoding, when declared.
   */
  min?: number | string;
  /**
   * The upper bound in the kind's raw encoding, when declared.
   */
  max?: number | string;
  /**
   * The declared cell limit, when present.
   */
  capacity?: number;
  /**
   * Gets the physical slots of exported members in logical order. Null uses contiguous slots.
   */
  cellSlots?: number[];
  /**
   * Gets the admitted runtime room of a growable row. Exports preserve it so a checkpoint resumes with the same memory reservation. Authored rows normally omit it.
   */
  reservedCapacity?: number;
  /**
   * What Overflow does with a write TryAdmitWrite finds outside the row's declared envelope, or that overflows raw 64-bit arithmetic.
   */
  overflow?: "Refuse" | "Saturate";
  /**
   * Whether growth at capacity evicts the oldest member.
   */
  evicts?: boolean;
  /**
   * Gets a value indicating whether the row holds paced answers: each of its cells is where a paced arg fold (argmax(row, x -> score, perTick: n)) lands, and the catalog generates the walk's state beside it (StatePace), one generated row a field keyed as this row is, so the walk rewinds, hashes and checkpoints as the cells do. Only a numeric keyed row with no value-over-time trait is paced.
   */
  paced?: boolean;
  advance?: StateAdvance;
  /**
   * The AUTHORED-RANDOMNESS facet: the declaration that a SITE's value is DRAWN rather than literal. One facet, one source family, one engine — an NPC-bark text site, a loot cell, a random census, and a drawn host backend are the SAME mechanism pointed at different sites.
   */
  draw?: {
    /**
     * The declared source to draw from, by name — or null when StateGenerator inlines one.
     */
    source?: CellName | null;
    /**
     * An inline anonymous source — or null when Source names a declared one.
     */
    generator?: StateGenerator | null;
    /**
     * When this site draws and whether it may be redrawn (see DrawTiming).
     */
    timing?: DrawTiming;
    /**
     * An authored seek, non-negative, default 0: a rebuild advances the generator by skip + cursor rather than cursor. Authored data, the same class as the seed ladder's own rungs — it never writes the persisted DrawCursor, which keeps counting raw words from zero exactly as an unskipped site's does.
     */
    skip?: number;
    /**
     * Whether samples use the keyed algorithm. Observers can price it without the authority key.
     */
    privateStream?: boolean;
  };
  /**
   * How many raw words this site's Draw has consumed, including rejections. Resuming seeks directly to that position rather than replaying earlier results. Stored in the document, so world.undo, world.save, and replay rewind a site's draw position with the same whole-document restore that rewinds an ordinary counter. Zero when Draw is null; refused negative.
   */
  drawCursor?: number;
  /**
   * This site's drawn masks — engine-minted bookkeeping a source under an exhausting GeneratorMode carries: one mask per context, by declaration ordinal, for a Markov source; exactly one for a weighted numeric source. Bit i is set when entry i has been drawn. Lives at the site rather than on the source row, which lets two sites reference one declared source and draw independently. Null or empty for a site whose source never exhausts.
   */
  drawnMasks?: string[];
  /**
   * How many values have ever been pushed into a Ring row — engine bookkeeping that names the next slot (cursor mod capacity) and how much of the ring is filled. Zero without the trait; refused negative.
   */
  historyCursor?: number;
  visibility?: StateVisibility;
  /**
   * Whether the declaration permits per-cell audience policies.
   */
  cellVisibility?: boolean;
  /**
   * A persisted token-keyed knowledge layer refreshed explicitly by the authority.
   */
  knowledge?: {
    /**
     * The integer/boolean property row keyed by stable token identity.
     */
    source: string;
    /**
     * A boolean board; true cells are currently observed.
     */
    mask: string;
    /**
     * The integer row, keyed by the same tokens, whose values are cells of the mask's topology. Several tokens may occupy one cell. Null selects the direct board projection where source, mask, and knowledge share a topology.
     */
    positions?: string | null;
  };
  /**
   * Marks a plain integer row as a guarded submission stamp: the row's own generation Sequence, the sole state a PhaseGuard checks and the mutation pipeline advances. Nothing about who may act, in what order, or under what deadline is engine knowledge any more — a turn order, a round counter, a ready or skipped bitset, and a deadline are all ordinary rows a world's own rules author and advance, and eligibility is the ordinary grant/admission system over whichever rows a rule ties to this one via PhaseOf. Submitting any mutation whose PhaseGuard matches this generation both admits the submission and, on success, advances the generation by one: the guard's presence on a mutation IS the turn's completion, so a world that wants several ungated moves before a turn ends simply leaves those rows untagged and reserves PhaseOf for the one row that ends it.
   */
  phase?: {
    /**
     * The generation. Advanced by the mutation pipeline after a guarded mutation naming this row succeeds; never written directly.
     */
    sequence?: number;
  };
  /**
   * The required phase protocol's row name.
   */
  phaseOf?: string;
  /**
   * The topology whose cell ordinals the values name.
   */
  valuesFrom?: string;
  /**
   * A StateRow's declared cell domain — the closed answer to "which keys does this row's storage admit" that IsKeyed/IsSlot/CellCeiling switch over, replacing the five hand-kept discriminators (a null Board, Tokens, Zone, KeysFrom, or History facet) inference used to read the same shape off of. Orthogonal traits — a row's Advance/Dynamics/Cycle/ Draw/Visibility/Knowledge/ Phase/PhaseOf/ Evicts/Min/Max/ Overflow — are unaffected by which case a row declares; every combination the validator already refused (a lattice row carrying advance, a phase row carrying capacity) is refused the identical way with the case substituted for the old field.
   */
  domain?: StateDomainSlot | StateDomainKeys | StateDomainKeysOf | StateDomainCellsOf | StateDomainRing | StateDomainTally | StateDomainWindow | null;
  /**
   * A CellsOf row's declared inverse: the board's cells are not authored directly but derived from a keyed Tokens row naming cells of the same topology and a Codes row keyed the same way, giving each token's code. Legitimate only on a Int or Bool row (TryProveDerivedDomain) whose EffectiveDomain is CellsOf and that carries no field trait — a document project's validator enforces both.
   */
  inverse?: {
    /**
     * The keyed Int row whose cell values name cells of the board's topology — a value naming no cell means that token is off the board.
     */
    tokens: CellName;
    /**
     * The row giving each token's code, keyed the same as Tokens — the same cell keys, in the same order, so index i of one names the same token as index i of the other.
     */
    codes: CellName;
  };
  dynamics?: StateDynamics;
  cycle?: StateCycle;
  clock?: ShapeNonNullable56;
  /**
   * The vector space name.
   */
  space?: string;
  /**
   * The integer values' symbolic domain.
   */
  enum?: CellName;
  /**
   * Whether writes are reserved for rules rather than external mutations.
   */
  ruleOwned?: boolean;
  /**
   * Whether this row is a drive-admission gate. When set, this must be a keyed row (IsKeyed) whose per-body cell — keyed by the body's 0-based entity index — is consulted before admitting a drive or action intent for that body: a nonzero cell refuses the body's intents until the cell reads zero again, checked fresh every tick. The engine does not interpret the row's name; several independently named gate rows may exist at once, any one of which can refuse. Legitimate only on a row declaring Capacity, and only for Int/Fixed/ Bool. Default false.
   */
  gatesDrive?: boolean;
  /**
   * A state row's field trait — carried only by a row whose Domain is CellsOf over a Field-kind topology: the row holds one Fixed scalar per cell of that topology instead of sparse board cells. Values are authored DECIMAL (like every lattice quantity), not raw Q48.16 bits; a field row refuses slot/keyed members (cells, capacity, advance, dynamics, draw -- per-cell draws are the spatial-draw seam, refused until it lands).
   */
  field?: {
    /**
     * The value every cell starts at before paint.
     */
    initial?: number;
    /**
     * The least value a cell holds.
     */
    min?: number;
    /**
     * The greatest value a cell holds.
     */
    max?: number;
    /**
     * World units of solid surface per unit of value above the lattice origin -- 0 for a row that is not geometry.
     */
    heightScale?: number;
    /**
     * The color the row's surface shades with — a #RRGGBB literal or a state.<row>[.<key>] Text-cell binding (WorldColor's shared grammar, resolved live at emit); defaults to white when no material is supplied.
     */
    color?: string | null;
    /**
     * Optional surface material using the creation palette vocabulary.
     */
    material?: PaletteEntryDocumentVariant2 | null;
    /**
     * Keep this row in lattice reactions and omit its surface and body coupling.
     */
    simulationOnly?: boolean;
    /**
     * The initial fills, applied in order over Initial.
     */
    paint?: WorldLatticeFill[] | null;
    /**
     * Marks this field a fluid MEDIUM, or null for an ordinary field. A medium field's value times HeightScale over the lattice origin is a free surface every active body samples each tick at its coupled cell — the same body-coupling ceiling Emit/ Expose resolve against — refused unless HeightScale is greater than zero (a surface-less medium is meaningless).
     */
    medium?: WorldLatticeMedium | null;
  };
  /**
   * The verdict trait on a state row: the row is a test expectation's answer. The row's own name is the verdict's name, Gate is the expectation in the author's words, the cell Status names carries NotEvaluated/Pass/ Fail, and every other cell of the row is a value the gate saw, written by the same rule effect that decided the status. A verdict row is an Int row, so a value the gate saw of a Fixed, Bool or Text row is held by a witness: a row of that kind naming this one in Witness, written by the same firing, refused at every door this row is refused at, and frozen when this row settles.
   */
  verdict?: {
    /**
     * The expectation, in the author's words — what a failing verdict names. Non-empty, at most MaxGateLength characters. A .puckexpect clause lowers its own source text here.
     */
    gate: string;
    /**
     * The cell key carrying the status code. Must be a declared cell of the same row.
     */
    status: CellName;
  };
  /**
   * A validated state-section row name or cell key — the base SafeName rule plus no dot anywhere, which is what makes the state.<row>.<key> HUD binding grammar unambiguous by construction: splitting a bound token on '.' can never mistake part of a row or cell name for a grammar separator, because neither can hold one. It holds no backquote either, the expression language's quote for a name, so every row and cell key can be written in an expression. A row's reserved slot key ("$value") is unaffected — '$' is neither a reserved character nor a dot, so it is already a legal CellName like any other author-chosen key, exactly the one reserved exception the substrate mints rather than authors. A generated name (GeneratedName, turn$east) is a legal CellName for the same reason; the doors an author writes through refuse it, not this type.
   */
  witness?: string;
  /**
   * A state row's federated import: the row holds another world's published value, the value of a row that world discloses to this one, and only that world writes it. The world it follows is a global destination this document declares; its authority observes that world as a session and adopts the delivered value at a tick boundary, as an ordinary state write its tape records, whenever this row no longer reads what the followed row reads. One value has one writer, the authority that owns it. Rules can read the adopted value on either authority.
   */
  follows?: {
    /**
     * The global destination whose world this row follows.
     */
    destination: string;
    /**
     * The row of that world this row holds. Absent is this row's own name.
     */
    row?: string | null;
    /**
     * How long the leader's value takes to arrive: the row reads what the leader's row read this long ago, each of the leader's writes arriving in order that long after this authority observed it. An author derives it from the distance between the two worlds over the speed the influence travels at. Zero, the default, adopts the leader's value at the next tick boundary. Until the first value arrives the row keeps its authored one. The values in flight are not checkpointed: a restored authority delays again from its first new observation, which is never earlier than the delay allows.
     */
    delaySeconds?: number;
  };
};

export type WorldStateSection = {
  /**
   * Document-owned cell rows. These remain mutation-addressable through state:<name>.
   */
  world?: WorldStateRow[] | null;
  /**
   * Per-body ephemeral counters and timers, compiled into each body's bounded ordinal arrays.
   */
  body?: (ActionStateSlot | null)[] | null;
  /**
   * Per-body counters and timers synchronized through the durable identity-document seam.
   */
  identity?: (ActionStateSlot | null)[] | null;
  /**
   * The lattice topologies the section's lattice-shaped rows lie over (see LatticeTopology; the document adds the physical WorldFieldTopology case).
   */
  lattices?: (LatticeTopology | null)[] | null;
  /**
   * The declared vector embedding spaces, or null for none.
   */
  spaces?: (StateSpace | null)[] | null;
  /**
   * The declared symbolic value domains a row may name, or null for none.
   */
  enums?: (StateEnum | null)[] | null;
  /**
   * The declared row families, or null for none.
   */
  families?: (StateFamily | null)[] | null;
  /**
   * The immutable record shapes used by pools.
   */
  records?: (StateRecord | null)[] | null;
  /**
   * The bounded instance pools and their initial or captured state.
   */
  pools?: (StatePool | null)[] | null;
  /**
   * Gets the bounded pools of endpoint pairs.
   */
  pairPools?: (StatePairPool | null)[] | null;
};

/**
 * Shapes a calibrated stick in physical input routing before it reaches a binding.
 */
export type WorldStickResponse = {
  deadzone?: number;
  exponent?: number;
  axial?: boolean;
};

export type WorldStorageDefaults = {
  /**
   * An explicit user-id override (a UUID string for a dev box or agent), or null to decline identity (local-only). Fed to the identity resolver's explicit-override source.
   */
  userId?: string | null;
};

/**
 * How a seat engages and views a surface backed by a topology.
 */
export type WorldTabletopEngage = {
  /**
   * The positive reach in world units.
   */
  radius: number;
  /**
   * Optional input edges for composing and releasing this route.
   */
  interaction?: WorldRouteInteraction | null;
  /**
   * Metric for measuring the route's reach.
   */
  distance?: WorldRouteDistance | null;
  /**
   * The board view's elevation above the horizontal, in degrees: 90 looks straight down, smaller leans toward the seat's side. Omit it to keep the current view. In (0, 90].
   */
  pitch?: number | null;
  /**
   * World units of room the board view leaves around the board's footprint. Non-negative.
   */
  margin?: number;
  /**
   * The chairs a seat sits in, each at one edge of the board facing across it; a seat sits in the one nearest where it stands. Omission supplies no chairs.
   */
  seats?: (WorldTabletopSeat | null)[] | null;
};

/**
 * One chair at a tabletop: the edge of the board a seat sits at, given as the way it faces.
 */
export type WorldTabletopSeat = {
  /**
   * The chair's facing relative to the board, in the convention of a spawn point's and a body's yaw: 0 faces the board's -Z (the chair stands at its +Z edge), 90 faces its -X, 180 its +Z and 270 its +X. The board turns with the placement that carries it, so a chair's world facing is this plus that placement's yaw, and a chair faces across one of the board's four edges: a whole number of quarter turns.
   */
  yawDegrees: number;
  /**
   * How far beyond the board's footprint edge, in world units, the chair holds the body that sits in it: the authority poses the body there, facing across the board, every tick it sits, and leaves it to its own motion when it leaves. Absent, the chair still takes one occupant but leaves the body where it stood. Non-negative.
   */
  setback?: number | null;
  /**
   * The height above the topology's origin, in world units, of the seated body's origin. Absent, the body keeps the height it stands at.
   */
  height?: number | null;
};

export type WorldTargetRegister = {
  /**
   * The game-authored register name.
   */
  name: string;
  /**
   * The greatest designation distance.
   */
  maximumRange: number;
  /**
   * The widest accepted body-forward cone.
   */
  maximumHalfAngleDegrees: number;
  /**
   * Whether solid world geometry must leave the segment unobstructed.
   */
  requiresLineOfSight: boolean;
  /**
   * An optional durable counter slot supplying the player's requested range.
   */
  rangeState?: string | null;
  /**
   * An optional durable counter slot supplying the player's requested cone half-angle.
   */
  halfAngleState?: string | null;
};

export type WorldTether = {
  /**
   * The non-negative, fixed-representable world-unit ceiling an attach aim searches along the body's facing direction — also the tether's rope length at attach (the resolved anchor's actual distance, always within this ceiling).
   */
  maxAnchorDistance: number;
  /**
   * The fixed-representable aim-assist cone half-angle, degrees, within [0, 180], an attach candidate's bearing must fall within around the body's facing. Honoured only by a collider-list contact provider; a field provider's own directed march has no candidate list to score bearings over and ignores it (see WorldSolidField.TryNearestSurfaceAlongDirection's remarks).
   */
  aimHalfAngleDegrees: number;
  /**
   * The non-negative, fixed-representable world-units-per-second the held ReelChannel reels the rope at — positive reels out, negative in (the channel's own sign selects direction; this is a magnitude).
   */
  lengthRate: number;
  /**
   * The non-negative, fixed-representable rope-length floor a reel-in clamps to.
   */
  minLength: number;
  /**
   * The non-negative, fixed-representable multiplier a detach applies to the body's velocity at the instant of release — 1 (the default) preserves it exactly, below 1 dampens, above 1 boosts.
   */
  releaseVelocityScale?: number;
  /**
   * The declared channel name (validated) whose rising edge attaches the tether. null leaves attach unreachable from any channel.
   */
  attachChannel?: string | null;
  /**
   * The declared channel name (validated) whose rising edge clears an active tether. null leaves detach unreachable from any channel.
   */
  detachChannel?: string | null;
  /**
   * The declared channel name (validated) whose held bipolar value drives the rope length every tick. null leaves reel inert.
   */
  reelChannel?: string | null;
  /**
   * The declared state.body/state.identity counter slot name this facet writes 1 while attached and 0 otherwise — the camera program's select op keys off it exactly as it keys off any other state.<row> value. null writes nothing.
   */
  modeState?: string | null;
};

export type WorldThemeBarStyle = {
  /**
   * The page name's opacity.
   */
  labelAlpha: number;
  /**
   * A chord hint's opacity.
   */
  hintAlpha: number;
  /**
   * An unbound slot's and an unheld modifier's opacity.
   */
  quietAlpha: number;
};

export type WorldThemeColor = {
  surfaceBase: BindableColor;
  surfaceRaised: BindableColor;
  surfaceInset: BindableColor;
  scrimPanel: WorldThemeScrim;
  scrimStrip: WorldThemeScrim;
  scrimChip: WorldThemeScrim;
  lineHair: BindableColor;
  lineSoft: BindableColor;
  textPrimary: BindableColor;
  textDim: BindableColor;
  textMute: BindableColor;
  accent: BindableColor;
  accentQuiet: BindableColor;
  accentInk: BindableColor;
  positive: BindableColor;
  warning: BindableColor;
  danger: BindableColor;
};

export type WorldThemeConsoleStyle = {
  /**
   * The color of an echoed input line and of the prompt.
   */
  echo: WorldThemeStyleColor;
  /**
   * The title band's height, px.
   */
  headHeight: number;
  /**
   * The selected input's highlight opacity.
   */
  selectionAlpha: number;
};

export type WorldThemeCursorStyle = {
  /**
   * The ring's opacity.
   */
  alpha: number;
  /**
   * The center dot's half-extent, as a fraction of the ring radius.
   */
  dotRatio: number;
  /**
   * The center dot's half-extent ceiling, px.
   */
  dotMaxHalf: number;
  /**
   * The hover label's clearance outside the ring, px.
   */
  labelGap: number;
};

export type WorldThemeGlowStyle = {
  /**
   * The halo's reach, px.
   */
  haloBlur: number;
  /**
   * The ring's alpha.
   */
  ringAlpha: BindableScalar;
  /**
   * The halo's alpha.
   */
  haloAlpha: BindableScalar;
  /**
   * The neutral tier's ring alpha.
   */
  neutralRingAlpha: BindableScalar;
  /**
   * The neutral tier's halo alpha.
   */
  neutralHaloAlpha: BindableScalar;
};

export type WorldThemeHudStyle = {
  /**
   * A gauge track's opacity.
   */
  trackAlpha: number;
};

export type WorldThemeIcon = {
  /**
   * The hairline stroke half-width every procedural glyph/icon draws with, in glyph-local units.
   */
  strokeHalfWidth: number;
};

export type WorldThemeKeycapStyle = {
  /**
   * The plate height the theme's px tokens are measured at, px: a plate of another size scales its hairline, radius and glow by its own size over this one.
   */
  referenceSize: number;
  /**
   * A resting plate's opacity.
   */
  restOpacity: number;
  /**
   * The badge disc's backing.
   */
  badge: WorldThemeStyleColor;
  /**
   * The badge's glyph.
   */
  badgeInk: WorldThemeStyleColor;
  /**
   * The seconds one march of a latched toggle's border takes around the plate; 0 draws the border still.
   */
  toggleMarch: number;
};

export type WorldThemeMotion = {
  /**
   * The medium duration (a transient's fade).
   */
  durMed: number;
};

export type WorldThemeRadius = {
  radius1: number;
  radius2: number;
  radius3: number;
};

export type WorldThemeRole = "SurfaceBase" | "SurfaceRaised" | "SurfaceInset" | "ScrimPanel" | "ScrimStrip" | "ScrimChip" | "LineHair" | "LineSoft" | "TextPrimary" | "TextDim" | "TextMute" | "Accent" | "AccentQuiet" | "AccentInk" | "Positive" | "Warning" | "Danger";

/**
 * One scrim's fill color plus its own alpha, split apart so a world can retheme opacity independent of hue — the two knobs a scrim (a translucent panel/strip/chip backing) actually varies. A player's high-contrast preference raises a scrim to HighContrastScrimAlpha when it authors less.
 */
export type WorldThemeScrim = {
  /**
   * The scrim's opaque fill color.
   */
  color: BindableColor;
  /**
   * The scrim's opacity, in [0, 1].
   */
  alpha: BindableScalar;
};

export type WorldThemeSection = {
  /**
   * The core color roles.
   */
  color: WorldThemeColor;
  /**
   * The spacing steps.
   */
  space: WorldThemeSpace;
  /**
   * The radius scale.
   */
  radius: WorldThemeRadius;
  /**
   * The type sizes.
   */
  type: WorldThemeType;
  /**
   * The stroke widths.
   */
  stroke: WorldThemeStroke;
  /**
   * The durations.
   */
  motion: WorldThemeMotion;
  /**
   * The procedural icon feel.
   */
  icon: WorldThemeIcon;
  /**
   * The component styles.
   */
  styles: WorldThemeStyles;
};

export type WorldThemeSpace = {
  /**
   * Two steps (8px in the default theme).
   */
  space2: number;
  /**
   * Three steps.
   */
  space3: number;
  /**
   * Eight steps (the stage margin).
   */
  space8: number;
};

export type WorldThemeStroke = {
  /**
   * The hairline outline width.
   */
  hairline: number;
};

/**
 * A component style's color: a core role by name (Role, so the component follows the world's palette), or its own literal, binding or keys (Color). Exactly one is authored.
 */
export type WorldThemeStyleColor = {
  /**
   * The core role the component takes, or null when it authors its own color. Omitted from the wire when null.
   */
  role?: WorldThemeRole | null;
  /**
   * The component's own color, or null when it names a role. Omitted from the wire when null.
   */
  color?: BindableColor;
};

export type WorldThemeStyles = {
  glow: WorldThemeGlowStyle;
  keycap: WorldThemeKeycapStyle;
  bar: WorldThemeBarStyle;
  console: WorldThemeConsoleStyle;
  cursor: WorldThemeCursorStyle;
  wheel: WorldThemeWheelStyle;
  toast: WorldThemeToastStyle;
  hud: WorldThemeHudStyle;
};

export type WorldThemeToastStyle = {
  /**
   * The chip's least height, px; zero shows no toast.
   */
  minHeight: number;
  /**
   * The status square's side, px.
   */
  iconSize: number;
  /**
   * The status rail's width, px.
   */
  railWidth: number;
  /**
   * The visible lifetime in milliseconds. Zero disables toasts.
   */
  holdMs?: number;
  /**
   * The success badge, or omitted for no badge.
   */
  okLabel?: string | null;
  /**
   * The error badge, or omitted for no badge.
   */
  errorLabel?: string | null;
};

export type WorldThemeType = {
  /**
   * The small label size.
   */
  microSize: number;
  /**
   * The monospace body size.
   */
  monoSize: number;
};

export type WorldThemeWheelStyle = {
  /**
   * A non-active ring's and the active ring label's opacity.
   */
  ringAlpha: number;
  /**
   * The active ring's and the hub's opacity.
   */
  activeRingAlpha: number;
  /**
   * The hovered sector label's opacity.
   */
  labelAlpha: number;
  /**
   * The gap between the hub's two labels, px.
   */
  hubLabelGap: number;
};

export type WorldTimelineSection = {
  /**
   * The clocks, each named once.
   */
  clocks?: (WorldClock | null)[] | null;
};

export type WorldToneCurve = {
  /**
   * The value the shoulder rolls into.
   */
  peak: number;
  /**
   * The linear section's slope.
   */
  contrast: number;
  /**
   * The exposed value where the toe gives way to the linear section.
   */
  linearStart: number;
  /**
   * The share of the range above LinearStart the linear section spans.
   */
  linearLength: number;
  /**
   * The toe's power: above one it darkens the shadows, below one it lifts them.
   */
  toe: number;
};

export type WorldTransferFullPolicy = "Retry" | "Refuse";

export type WorldTune = {
  /**
   * The row's stable name — its mutation address and the handle a speaker's Tune references.
   */
  name: string;
  /**
   * The referenced document's file path.
   */
  source: string;
  /**
   * The SHA-256 hex64 of the referenced document's canonical bytes.
   */
  hash: string;
};

export type WorldTurn = {
  /**
   * Turn speed in radians per second at full authority (the profileless fallback counterpart to Value).
   */
  rate: number;
  /**
   * The longitudinal (drive) or local (grounded/free) speed, world units per second, at which steering authority peaks — authority rises linearly from zero at standstill and falls linearly past it toward Falloff at the kit's resolved move speed. Omitted (the default): full authority at every speed, the behavior every kit authoring no curve keeps.
   */
  referenceSpeed?: number | null;
  /**
   * The fraction of full steering authority remaining at the kit's resolved move speed, in [0, 1]. Unread while ReferenceSpeed is omitted.
   */
  falloff?: number;
  /**
   * The pitch rate (rad/s) a drive kit's Pitch channel commands; 0 (the default) locks the drive frame planar (the ground and hover variants). Positive selects the flying variant's pitched facing, clamped inside the integrator so the frame can never flip past vertical.
   */
  pitchRate?: number;
  /**
   * The drive pitch clamp (radians): how far the flying variant's facing may climb or dive before the integrator holds it, so it can never flip past vertical and invert the yaw frame mid-flight. Unread while PitchRate is zero.
   */
  maxPitch?: number | null;
};

export type WorldTurnAround = {
  /**
   * The body timer register the move runs on; the body declares it.
   */
  timer: string;
  /**
   * The angle, radians in (0, π], between the push and the heading past which a push turns the body round.
   */
  beyond: number;
  /**
   * The planar speed, world units per second and scaled with the body as its speed is, at or above which the body turns round rather than turning at the facing's rate. Zero turns round from standing too.
   */
  above?: number;
  /**
   * How long the body brakes holding its heading before it pivots, seconds; zero pivots at once.
   */
  skid?: number;
  /**
   * How long the pivot takes, seconds; positive. A step that ends inside it turns the heading through its share of the remaining angle, so the last step lands it on the push.
   */
  spin?: number;
};

export type WorldUpTurnRates = {
  /**
   * The ceiling on how fast a solved gravity field may turn the up axis. Crossing this rate lets an attractor's pull replace the world's own as one continuous roll rather than a single-tick inversion; every ordinary reorientation turns far slower and is untouched.
   */
  field?: number;
  /**
   * The ceiling on how fast a measured ground-contact normal may turn the up axis — a discontinuity filter, not a smoothing rate: it should sit an order of magnitude above the fastest curvature this kit's own top speed can walk, so ordinary running adopts the surface exactly and only a collider crease is spread across a few ticks. Each rate is non-negative, and a positive rate must stay positive after Q48.16 compilation.
   */
  contact?: number;
  /**
   * The weakest solved gravity field, in metres per second squared, that gives the body an up: a field at least this strong turns the up axis toward it, measures its hold cones and decides which surfaces are ground, and a weaker one moves the body without turning it and reads as the weightless fact. 0 (the default) lets every field that pulls at all orient the body, so only a body in no pull at all is weightless. Non-negative.
   */
  minField?: number;
};

export type WorldUpdateDefaults = {
  /**
   * The release channel this install tracks (e.g. stable, beta). Null = the app's own default channel.
   */
  channel?: string | null;
  /**
   * A portable relative subdirectory under the host's updates directory. Null uses that directory itself. An absolute install root belongs in trusted local update configuration, never in a world document.
   */
  cacheRoot?: string | null;
  /**
   * Seconds between automatic update.check attempts. Null = the app's own default; 0 disables automatic checking (a manual update.check still works).
   */
  checkIntervalSeconds?: number | null;
  /**
   * The number of most recently installed versions the launcher keeps beyond the current, rollback target, pending and running ones. Null = the app's own default.
   */
  keepVersions?: number | null;
};

export type WorldViewDefaults = {
  /**
   * The authored chase framing, or null for a document that seats no body; SeatRig is what a reader resolves through.
   */
  seatRig?: WorldCameraProgram | null;
  /**
   * The authored constraints for live seat camera input, or null for a document that seats no body; SeatControl is what a reader resolves through.
   */
  seatControl?: WorldSeatViewControl | null;
  /**
   * The directory holding the graph compiler's dxc, or null to resolve it by bare name through the ordinary executable search path — never an environment variable.
   */
  shaderToolchain?: string | null;
  /**
   * The authored views.graphs frame-graph instances (empty = none declared).
   */
  graphs?: (WorldViewGraph | null)[] | null;
  /**
   * The graph scheduler's price ceiling, or null for none.
   */
  graphBudget?: WorldViewGraphBudget | null;
  /**
   * The views.graphs row the display shows and captures read, or null for the render graph composition synthesizes from the document around WorldViewGraphs.WorldInstance and WorldViewGraphs.MainInstance. A world that names its root authors its whole render graph, the sdf.world package row included.
   */
  root?: string | null;
  /**
   * The post-process passes the synthesized root graph runs over the composed frame, in order, before the overlay, or null for none. A world that names Root authors its whole graph and names none.
   */
  post?: (WorldViewPostPass | null)[] | null;
  /**
   * Per-view render quality and tier floors; a row named * supplies the defaults.
   */
  quality?: (WorldViewQuality | null)[] | null;
  /**
   * The named camera programs no camera or seat resolves through directly: the framings a SelectProgram or Blend names, such as the cases a seat rig selects between. Programs is what a reader resolves through.
   */
  programs?: (WorldCameraProgram | null)[] | null;
  /**
   * The ease into or out of the built-in seat ladder (the composition no authored layout selects), or null for the neutral WorldViewTransition defaults (a cut). An authored layout brings its own envelope.
   */
  builtinTransition?: WorldViewTransition | null;
  /**
   * The framings a seat's camera eases to while their conditions hold (WorldSeatFraming), or null for none.
   */
  framings?: (WorldSeatFraming | null)[] | null;
  /**
   * How early the world's portals warm the worlds behind them, in metres of walk, or null for DefaultPortalLead; PortalLead is what a reader resolves through. Finite and non-negative.
   */
  portalLead?: number | null;
  /**
   * Additional normalized viewport coordinates for the patrol tool.
   */
  patrolSamples?: WorldPatrolSample[] | null;
  /**
   * The named camera in cameras presented when no local seat or session camera frames the world; absent uses the neutral origin camera.
   */
  defaultCamera?: string | null;
  /**
   * Gets the authored limit on nested screens, or null for the default limit.
   */
  nestingDepth?: number | null;
  /**
   * Gets the authored named layouts. The absence-coalesce lives in the accessor for the same reason Elements's does.
   */
  layouts?: (WorldViewLayout | null)[] | null;
};

export type WorldViewGraph = {
  /**
   * The instance's stable name (a SafeName, unique within the section), which another row's input, a layout slot and a capture name.
   */
  name: string;
  /**
   * Where the instance's graph comes from, or null for a row that names a Package: a puck.render.graph.v1 graph document, a one-off shader source file, which reads as a one-pass graph, or a puck.shader.package.v1 package directory, which loads with its source tree gone. It resolves beside the document that authors it (WorldDocumentPaths), like every relative path a document authors.
   */
  source?: string | null;
  /**
   * The engine package whose producer renders the instance, such as sdf.world, or an uploaded producer's source package, source.<producer id>, opened from Settings and converted once a frame at most however many instances read it, or null for a row that names a Source. A package instance reads no input and takes no time scale, output or override.
   */
  package?: string | null;
  /**
   * How often it refreshes, or null for every frame something visible reads it.
   */
  refresh?: WorldViewGraphRefresh | null;
  /**
   * The external versions of its graph bound to other instances' outputs, or null for none.
   */
  inputs?: (WorldViewGraphInput | null)[] | null;
  /**
   * The instance clock's rate multiplier — presentation only, never simulation state. Default 1; 0 freezes the clock.
   */
  timeScale?: number;
  /**
   * The image version the instance shows, or null for the source's first declared output.
   */
  output?: string | null;
  /**
   * This instance's parameter overrides, keyed by pass name; each value is that pass's config object keyed by field. A field absent here keeps the default the shared source declares, so two instances of one source differ only in what they override. The source's config schema binds them when a boot, a world.load or world.reload, a commit, or an upsert names them (the server reads the source, and refuses a value by name), and again when a graph installs (the host binds them into its passes). null overrides nothing.
   */
  overrides?: {
    [k: string]: unknown;
  } | null;
  /**
   * A source package row's producer settings, which its producer opens the image with and its shape validates, as a screen's producer source's settings are, or null for the producer's defaults. Only a row naming a source package (source.<producer id>) takes settings.
   */
  settings?: {
    [k: string]: unknown;
  } | null;
  /**
   * This instance's bound parameters, keyed by pass name and then by config field: a number, or a state.<row>[.<key>][.$target] token naming a Fixed or Int cell whose value the pass reads through its state mirror slot, eased by default. A field a row names both here and in Overrides is refused by name, and a binding that does not resolve leaves the field at its source's default. null binds nothing.
   */
  parameters?: {
    [k: string]: {
      [k: string]: BindableScalar;
    } | null;
  } | null;
  /**
   * The quality tier the instance renders at, from the authored quality vocabulary: the variant of its source's package it loads, or the tier its source compiles for where no package holds it. A tier selects how the passes compute and never what they read, so two documents differing only in a row's tier present the same state. null loads the variant no tier names.
   */
  tier?: QualityTier | null;
  /**
   * How a layout slot showing the instance fits its image: Stretch fills the slot whatever the two aspect ratios, and Contain shows the whole image at its own aspect ratio, centred, with letterbox bars where it does not reach the slot's edges, which a pointer passes through to the game. A window capture's aspect ratio is the captured window's, whatever its profile extent. A pane is never cropped, so Cover is refused. null stretches.
   */
  fit?: SourceFit | null;
};

export type WorldViewGraphBudget = {
  /**
   * The pass-pixels (passes times rendered pixels) those instances may spend in one presented frame; the stalest due instance is admitted first and the rest read their latest completed output. 0 sets no ceiling.
   */
  passPixelsPerFrame?: number;
  /**
   * The bytes every bound parameter together may owe its pass on a tick that moves its row, or 0 for no ceiling. A document whose bindings exceed it is refused, naming the graph and the binding that crosses it.
   */
  bytesPerTick?: number;
  /**
   * The bytes every bound parameter together may owe its pass on each presented frame between ticks, or 0 for no ceiling, refused the same way.
   */
  bytesPerFrame?: number;
};

export type WorldViewGraphInput = {
  /**
   * The external version of the instance's graph document the binding fills.
   */
  resource: string;
  /**
   * The views.graphs row whose output fills it. Naming the row's own instance reads its previous frame.
   */
  instance: string;
  /**
   * Whether the read takes the producer's previous completed frame, which lets two instances show each other. Default false: the producer renders first in the same frame.
   */
  previousFrame?: boolean;
};

export type WorldViewGraphRefresh = {
  /**
   * The instance renders at most once every this many presented frames, or null when Hertz states the rate.
   */
  divisor?: number | null;
  /**
   * The most renders a second, or null when Divisor states the rate.
   */
  hertz?: number | null;
};

export type WorldViewLayout = {
  /**
   * The layout's stable name (the view.override layout override handle; unique within the section).
   */
  name: string;
  /**
   * The joined-seat count this layout composes for, or 0 for the catch-all. Default 0.
   */
  seatCount?: number;
  /**
   * The ease into this composition when it becomes active: how long it takes and how far the render scale dips while it runs. Absent is the neutral WorldViewTransition, a cut with no dip.
   */
  transition?: WorldViewTransition | null;
  /**
   * Gets the slots, in order. The absence-coalesce lives in the accessor for the same reason Elements's does.
   */
  slots: WorldViewSlot[];
};

export type WorldViewPostPass = {
  /**
   * The pass's name in the root graph (a SafeName, unique within the section and distinct from every views.graphs row, whose place pass the root names after the row), which a probe parameter's post target names.
   */
  name: string;
  /**
   * The post-process package the pass runs, a render graph package id such as sdf.film-grain, checked against the host's catalog at document load.
   */
  package: "sdf.film-grain";
  /**
   * The package's config values, each absent field at its default, or null for every default. The graph compiler binds them against the package's schema when the root graph is composed, and a boot refuses a value that does not bind, naming the row.
   */
  config?: unknown;
};

export type WorldViewQuality = {
  /**
   * The render view's instance name, or * for the player-view defaults.
   */
  name: string;
  /**
   * The scalar allocation ceiling, or null to inherit the render defaults.
   */
  renderScale?: number | null;
  /**
   * The lowest dynamic grid tier, or null to use the selected tier's floor (Quarter by default).
   */
  renderScaleFloor?: WorldRenderScaleTier | null;
  /**
   * The authored quality preset whose floor this view uses.
   */
  tier?: QualityTier | null;
};

export type WorldViewSlot = {
  /**
   * The rect's left edge, normalized [0, 1]. Default 0.
   */
  x?: number;
  /**
   * The rect's top edge, normalized [0, 1]. Default 0.
   */
  y?: number;
  /**
   * The rect's width, normalized (0, 1]. Default 1, so a slot that authors no rect fills the window.
   */
  width?: number;
  /**
   * The rect's height, normalized (0, 1]. Default 1.
   */
  height?: number;
  /**
   * The authored camera name filling this slot, or null for the seat that owns it (or the instance named by Instance).
   */
  camera?: string | null;
  /**
   * The views.graphs row name whose output fills this slot, or null for a seat or camera slot.
   */
  instance?: string | null;
};

/**
 * The transition envelope of a composition change: how long the ease takes and how far the render scale dips while it runs. A layout carries one as Transition and the built-in seat ladder as BuiltinTransition; the defaults are neutral, a cut with no dip.
 */
export type WorldViewTransition = {
  /**
   * How long the ease takes, in seconds; 0 is a cut. Default 0.
   */
  seconds?: number;
  /**
   * The render scale (0, 1] applied to every slot mid-transition; 1 is no dip. Default 1.
   */
  renderScale?: number;
};

/**
 * A character voice over an existing synth patch or an authored syllable sample set. HUD Text elements speak their resolved text on visible arrival or change. Pitch and formant scales distinguish speakers; cadence and pace determine the integer audio-frame schedule. Identity babble also uses the patch and cadence selectors; absent selectors mean no identity babble.
 */
export type WorldVoiceProfile = {
  /**
   * The referenced Name (must resolve when declared).
   */
  patchId?: string | null;
  /**
   * The base spacing in 240 Hz audio ticks: 1..240 for HUD text, any positive value for count-based identity babble.
   */
  cadenceTicks?: number | null;
  /**
   * Pitch relative to the patch, 250..4000; 1000 leaves it unchanged.
   */
  pitchThousandths?: number;
  /**
   * Vowel formant frequency scale, 250..4000.
   */
  formantThousandths?: number;
  /**
   * Speech speed, 250..4000; 2000 halves each character's interval.
   */
  paceThousandths?: number;
  /**
   * Optional syllable-bank document path, replacing synthesis for HUD text.
   */
  sampleSet?: string | null;
  /**
   * Optional SHA-256 content pin of the canonical SampleSet manifest so a delivered world with no document directory resolves its voice samples through Resolver.
   */
  hash?: string | null;
  /**
   * The optional pronunciation and pause groups.
   */
  sounds?: WorldSpeechSoundList | null;
};

/**
 * Selection of a single token from a zone.
 */
export type ZoneSelector = "Key" | "First" | "Last" | "Random" | "Slice";
