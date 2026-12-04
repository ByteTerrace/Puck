# Recurring hazards

Most high findings in Puck's reviews come from a few code shapes. This page names them, says what closes each, and says how each is detected: an exact analyzer in [`Puck.Analyzers`](../../src/Puck.Analyzers/README.md) that fails the build, a [`puck scan`](../reference/cli.md#puck-scansource-sweep) heuristic a person triages, or review alone. Read it before changing code these shapes touch; a reviewer hunts for them by name.

A check finds the next instance, while a structure (a type, one door, a derived view) leaves it no representation, so prefer the structure. A new check is either an exact analyzer, when the rule is decidable from the compiled program and its marks, or a `puck scan` heuristic, when it needs judgement; no third tool is added.

| Shape | Detection |
|---|---|
| [An invariant kept by convention](#an-invariant-kept-by-convention) | Review |
| [A result a caller can drop](#a-result-a-caller-can-drop) | `OUTCOME001`-`004` |
| [A reference captured across a replacement](#a-reference-captured-across-a-replacement) | `STALE001`-`003` |
| [Two copies of one computation](#two-copies-of-one-computation) | `puck scan --only clones` for C#; review for C# and HLSL pairs |
| [Recorded versus derived](#recorded-versus-derived) | `puck scan --only identity-counters` |
| [One local fault poisoning a global query](#one-local-fault-poisoning-a-global-query) | Review |
| [A cache that cannot help](#a-cache-that-cannot-help) | `puck scan --only exact-keys` |
| [Unbounded retention](#unbounded-retention) | Review |

## Silent invariants

Running the World shows most defects. These classes break without a visible symptom, so a change in a class marked review-only gets an adversarial review by another model family ([review-passes](../../.claude/skills/review-passes/SKILL.md#when-a-lane-gets-a-review)); every other change is checked by running it. A class leaves the review column when a check or a structure covers it.

| Class | What catches it | Review-only |
|---|---|---|
| Determinism: same document and input, bit-identical state | `puck test --reproduce`; fixed-point `Puck.Maths` types in simulation state | No |
| The C# and HLSL shader interface: bindings, block layout, strides | One `ShaderInterface` generates both sides; `ShaderInterfaceLayout.Mismatch` refuses a module that disagrees | No |
| The SDF field's C# and HLSL readers: dispatch over every op, shape, blend and relief row, and every formula `SdfFieldFormulas` shares | One catalogue entry per member generates both dispatches, and one formula lowers to both readers ([sync pairs](../../.claude/skills/rendering/references/sync-pairs.md#instruction-semantics-shared-by-both-interpreters)); `puck shaders generate --check` and `SdfIsaFingerprint.Field` refuse drift | No |
| The SDF ISA's hand-written halves: the packed program layout and its HLSL decoders (`SdfProgram.IsaLayout`), and the target-escape shapes' C# and HLSL readers (`ConvexPolygon`, `Path`, `Sweep`, the ellipse projection) | Convention; `SdfFieldDeviceLawTests` samples agreement | Yes |
| An exactness-preserving skip in an exact evaluator: a cull, certificate or bound claiming a skipped part could not change the answer (`SdfFieldEvaluator`'s segment hierarchy, relief certificates, region tapes) | Counterexample tests at the arithmetic edges (overflow, seeds, ties); sampled agreement misses them | Yes |
| [A reference read after its replacement](#a-reference-captured-across-a-replacement) | `STALE001`-`003` | No |
| GPU fences and resource lifetimes: a buffer retired, reused or resized while a queue still reads it | Review | Yes |
| Render-graph instances emitted as one joint racing when a package writes GPU state another instance shares | `RenderGraphRuntime.PlanJoints` breaks a joint at a declared edge, a bound reservation, or a shared buffer either instance writes or transitions. Writes and transitions made through package bindings outside the graph's resource plan are review's | Yes |
| A GPU read indexed by GPU data (a raster hit's draw and triangle, a record from an earlier frame) past its buffer: Direct3D 12 reads zero, Vulkan loses the device intermittently | A lost Vulkan device names the passes in flight (`VK_NV_device_diagnostic_checkpoints`); GPU-assisted validation sees it only on a run where the read happens | Yes |
| Process environment reads and any-address listeners | `ENV001`, `NET001` | No |
| A SHA-256 key outside the trust sites, or a private FNV accumulator | `HASH001`, `HASH002` | No |
| A client-held document leading back into the authority's store: a state-bound value or `WorldStateReader` binding that reads the server's arena or clock from the frame | One door per client sink: `WorldClient.Definition` and `WorldSessionMirror`'s document are only what `WorldDocumentStateView.Adopt` returns, bound to the sink's own delivered cells; only the server calls `WorldStateReader.Bind`; `DeliveredStateConformanceLawTests`. A new `IClientSink` that keeps a delivered document without adopting it is review's | No |
| A crossing step acting before its record is durable (an arrival embodied, a departure committed, a lease accepted while the record is in flight), or a gap in an authority's crossing sequence | One door, `WorldServer.RecordCrossingHeld`: one record in flight at a time, `Pending` until a durable answer advances the sequence, settled at a tick boundary (`SettleCrossingIfAnswered`, `DecideCrossingAsync`); a checkpoint refuses while a record is in flight (`WorldPersistence.TryCaptureCheckpoint`); a commit's cohort is undone before the record goes out (`WorldPopulation.RestoreGeneration`); `CrossingInFlightLawTests` | No |
| A wait across threads or subsystems: one subsystem holding another's thread on its progress, or a wait with no deadline or reason | Review, until the job system's one scheduler and the control plane's guaranteed phase cover it | Yes |
| A recipient's write answered by a row it cannot read: a submission spelling a withheld row answered differently from one spelling no declared row, or a write whose footprint holds a withheld row answered by its contents | One door, `WorldRecipientMutations.Admits`, whose footprint is derived from the name registry (`WorldMutationNames`, `WorldSpelledNames`, `WorldRowDeclarationNames`, `WorldRowKeys`); `WriteDoorFootprintLawTests` probes every name position the registry reaches; `WorldMutationNames.Uncovered` and `puck registry --check` refuse an unread or unclassified position | No |
| A recipient handed a row image built for another audience, or one kept across a write that changed what its audience may read | `WorldDisclosureImages.Pass` reads only the store and a mask its table makes, and builds bytes and image in one walk (`WorldStateDisclosure.VisitRow`); one door, `WorldDisclosureImages.Reading`, shares a composition only between equal masks; every write drops the image; inside an open journal scope nothing is kept (`WorldDisclosureImages.Settled`); `DisclosureImageLawTests`. A new input to a cell's readability with no witness in the kept mask is review's | No |
| A session mirror presenting another stream's image its own disclosure withholds (a follower or leader whose class moved, a shared image carrying one recipient's record) | One door, `WorldImageClasses.Judge`, binds a follower to a leader only while their `WorldRecipientView.DisclosureClass` values match and neither stream carries an input publication; every binding change travels the authority's outbox in order. That the class names everything a composition reads, and that a sink reports eligibility honestly, is review's | Yes |
| A recipient's state write refused by a unit it does not name, or admitted though a unit it binds fails an authority check | `WorldServer.TryValidateWrittenBindings` admits the units `WorldDefinitionValidator.TryValidateBoundUnits` reaches, through the same partition as a document edit; `BoundWriteValidationNoninterferenceLawTests`. The [bound-write checkpoint](../plans/disclosure.md#bound-write-validation-checkpoint) lists the remaining cases | No |
| A document write judged by a unit it does not name: a validator reading past its declared parts, or a hidden unit refusing an unrelated edit | One partition table (`WorldDefinitionValidator.Partitions`) owns every document part, a change runs only the units it reaches (`TryValidateChange`), and a recorded read past a partition's parts refuses (`WorldDocumentReads`); `ValidationPartitionLawTests`. Derived tables cached per definition (`WorldFaceCatalog`, `WorldInputCatalog`) and `WorldPrototype.DiffersInShadingAlone` are not recorded | No |
| A search job keeping its walk across a change in the arena's byte total or key ledger its admissions were made against | Shared ceilings are compared at one door, `StateArena.FitsCeilings` (and `StateArena.RefuseHeadroom`), which reports to the walk's `ArenaHeadroomWatch`; `ArenaSearch.HeadroomStands` restarts the job; `ArenaSearchHeadroomLawTests`. A new ceiling comparison in `StateArena` that skips the door is review's | Yes |
| A world's capture answered from held content while something in it moved (a dresser input `WorldRoutedScene.TryRefit` does not compare, or a time-driven change with no early record) | One door, `SdfWorldResidency.TryHoldContent`, armed only after two full captures compose one content (`SdfWorldTables.CaptureContentSignature`) and refreshed at least `SdfWorldResidency.ContentHoldHertz` times a second; `world.rates off` disables it | Yes |
| A probe relight reusing stale directional visibility when an input changes the facing test or shadow ray (`sdfProbeShade`) | `KeptLights` requires the same hits and lighting version and checks changed geometry against the shadow segment; the device checks the batch revision, traversal and direction bits. New inputs to the reuse decision are review's | Yes |
| Trust boundaries: grants, federation, admission, credentials, a cap on what a sender claims, and a write's checks that read past its declared footprint | Review | Yes |
| Deleting, moving or rewriting files and persisted data outside the intended root or shape | Review | Yes |
| [An invariant kept by convention](#an-invariant-kept-by-convention), [unbounded retention](#unbounded-retention), [one local fault poisoning a global query](#one-local-fault-poisoning-a-global-query) | Review | Yes |

## An invariant kept by convention

A cache stays valid only while every writer remembers to bump its version; a routine is right only for the shapes its author pictured. Each holds until the next writer or case arrives. Open instances:

- A body's simulation continuation has no single write door ([the body's write door memo](../plans/body-state-door.md)).
- A seat's intent is composed from client view state (`WorldSeatViewState`) and the delivered pose, so a teleport must re-establish everything that composition reads, and nothing enforces it; a new input-relevant view field owes the same handling as `WorldBody.SnapYawToPlanarIntent` and `WorldSeatViewState.ObserveBody`.
- A synchronous door on the pump thread (one that completes a resumable operation or throws, such as `WorldServer.Advance`) must use `WaitDeadline.Synchronous`, which `HostWaits` never clips; nothing makes a new door choose it.
- The cascades' exit layer assumes a caster encloses a solid (`SdfMeshDraw.EnclosesSolid`); a body clipped at a portal's glass breaks it ([lighting packet](../plans/open-items.md#lighting-and-gi)).

**Closed by** one door that moves the version (a storage type the writer reaches only through an accessor), or a type that cannot represent the unpictured case, as `SdfWorldPassRecorder.TargetsHoldClear` and `WorldDocument.SnapshotCarrier` do. **Detected by** review: whether an invariant has one enforcing place is a design question no syntax shows, so a lane names the invariant and its enforcing place in its commit.

## A result a caller can drop

A method reports failure beside its value (an `out` flag, a `bool`) and a caller discards it, or a nested call's success overwrites an outer failure. **Closed by** carrying the fault in the value: `Outcome`, `Resolved<T>` and `Verdict` ([rule faults](../decisions/state-and-language.md#rule-faults)), whose default is the faulted case. **Detected by** `OUTCOME001`-`004` in every build ([the rules](../../src/Puck.Analyzers/README.md)). They cannot see a bool held in a local and never read, an outcome passed to a method that ignores it, or an arena read with a literal key.

## A reference captured across a replacement

A host can swap a live object while code holds the old one: a document install or checkpoint restore replaces the state arena, with its scratch and journal. A local taken before the swap names the old instance after it, as `RuleEvaluator`'s delivery, fixpoint and evaluation paths once did. **Closed by** reading the live object from its owner after the call, or moving the work after the call into a method that reads it there (`RuleEvaluator.Deliver`). **Detected by** `STALE001`-`003` from the `[Replaceable]` and `[Replaces]` marks in `build/ReplacementAttributes.cs` ([the rules](../../src/Puck.Analyzers/README.md)).

The rules cannot see a replacement reached through a delegate, event, reflection, constructor or framework interface, or a capture held in another object's field. These gaps stay open until the [analyzer's soundness item](../plans/open-items.md#agent-tooling-and-skills) closes them: a getter returning its field through a local, an auto-property or `??=`; catch and finally paths after a refresh; a read inside a local function or lambda a later call runs; an async replacement completing after the capture; and an inherited root accessor across assemblies.

## Two copies of one computation

The same formula written twice drifts: one copy is fixed or extended and the other is not, as the C# and HLSL Superellipsoid and Capsule once did. Remaining C# and HLSL pairs include the box cull (`SdfMeshCull.Keeps`, `sdf-mesh-selection.hlsli`) and the irradiance probe gather (`SdfMeshIrradiance`, `shade/sdf-mesh-irradiance.hlsli`), which `SdfMeshIrradianceGatherDeviceLawTests` holds equal.

**Closed by** one implementation every caller shares; for a C# and HLSL pair, one generated from the other (`SdfFieldFormulas`) or an agreement law evaluating both on the same inputs. **Detected by** `puck scan --only clones` for C#: type bodies, callable bodies, blocks and expressions fingerprinted with identifiers and literals abstracted, so renamed copies collide. A C# and HLSL pair is review's: a lane that writes one side names the other in the change.

## Recorded versus derived

A value the replay or restore can derive is recorded anyway and the two disagree, or a process-local counter names simulation state, so a restored run mints different identities. The inverse is a cache of what a pass last saw steering a simulation decision: a decision reads only checkpointed state, and a cache may only skip work whose result it cannot change. The same shape appears outside simulation: a published copy named by a version someone types (a Template Spec, which `puck azure check-template-specs` now compares with its source), and a derived product's identity that leaves out the code that derives it (`CodeIdentity` includes the walker's own module version).

**Closed by** deriving the value from what is recorded, or carrying the counter in the minting object's checkpoint codec (`WorldHandleTable`'s `Capture` and `Restore`). **Detected by** `puck scan --only identity-counters`: an integer field of the simulation projects that hands out an identity and that no checkpoint, snapshot or codec member of its type mentions. It matches names, so a person decides. `WorldSessionResolver`'s generation counter is an unconfirmed open case.

## One local fault poisoning a global query

One bad input spoils an answer every caller shares, as one unbounded shape once collapsed the world field's frame for every query. **Closed by** bounding the input where it enters (a shape without a bound is refused or given its own frame), so a global answer is built only from inputs that meet its precondition. **Detected by** review.

## A cache that cannot help

A cache keyed on inputs that move every frame never hits and still costs its lookups and memory, as rings keyed on float bits did for the chase camera's clearance sweeps. **Closed by** keying on the resolution the answer is good for (a bound it was computed under, a quantized key), holding the answer on its owner (`WorldFieldAnswer`, `SdfPortalSight`), or deleting a cache whose hit rate does not pay; a counter of reused and recomputed answers shows which. **Detected by** `puck scan --only exact-keys`: cache keys comparing float, vector or fixed-point members exactly, equality of float bit patterns, and comparison against a remembered continuous field. Exactness is right where a value is copied rather than recomputed, which the person triaging decides.

## Unbounded retention

A collection that grows with the session (a cache without eviction, a log, a per-entity table outliving its entities) leaks on a long run. A product shared by a content key retains the same way when its input holds something of one owner the key does not name, as a rig shared by a creation's hash would carry one world's state-bound holders into every world sharing it (`WorldPrototype.Rig` gives such a document its own rig). **Closed by** a bound, an owner whose lifetime ends the entry, or a key whose bytes hold every value the product carries. **Detected by** review, and by a heap trace's retention paths (`puck host heap --path`) when ended owners pile up.
