# The foundation jam

The owner rested frame-rate work as a campaign and pointed the machines at areas that have had little focus. Each
machine owns its areas outright, works them through to a definition of done, and reports what landed, what was measured
and what's blocked here. Frame-rate defects that other work exposes (a hitch, a GC pause, a pattern in the frame graph)
are fixed at their cause as they're found. Labs improve by extraction: what a lab writes by hand moves into a
standard module the lab, the gallery and any author compose.

## Areas and owners

| Area | Owner | Done when |
|---|---|---|
| Client/server play | Steam Machine partner | A Steam Machine seat joined to a `gallery-root` authority on the 4070 plays as it does locally, with sane prediction and correction counters on the benchmark route with `--remote` |
| Memory and streaming | RTX 2060 partner | A world is resident once however many views show it, far or unseen work streams, each device holds its host and device bars in play, and a player's bake degrades rather than fails |
| Rules engine | Lead machine, Claude lane | The rules engine is measurably faster on the worlds that use it, its features are solid under a lab that stresses them, and the lab composes standard modules |
| Physics and contact | Lead machine, Claude lane | Contact answers come from the field and agree with what's drawn, rigid bodies behave in their lab, and that lab composes standard modules |
| The .puck language | Lead machine, Codex lane | The research reports' top items and the partners' traced findings land, each with its spelling-equivalence or diagnostic law |
| Shade edit loop | Lead machine, Codex lane | Reverting a shade edit compiles nothing, glass needs are derived per material, and both shading tiers agree |
| Avatar modules and state solvers | Lead machine, after a lane frees | The module system the plan describes is built as engine machinery; the Moth's suit art waits for the owner's eye |

## Owner calls queued overnight

- **The Codex subscription.** Codex hit its usage limit, so the non-Claude lanes on the lead machine run on
  Antigravity until it resets. Swapping subscriptions is the owner's.
- **Remote seats at the gallery's stations.** A seat joined from another machine can sit at the board-games lab's
  tables, because the lab's visitor admission grants Control over its stations
  (`visitorAdmissionRow(..., controls: gameStationControls(...))`). `gallery-root`'s admission grants visitors
  Observe only, so remote seats can't sit at the gallery's twelve stations. Granting it is a gallery document
  change, which waits for the owner to say how.
- **The two parked lane branches,** `lane/restart-continuity` and `lane/pixel-shade`. Later work supersedes both, but
  they hold unmerged work, so deleting them is the owner's.

## Landed

- **Rules engine** (`jam-rules`): a binding's verdict cache names only its own family member's rows, so one station's move no longer
  unseats every station's verdicts (board-games-stress: version-door skips 138194 to 868432 of 1663495 evaluations over
  1801 ticks, state hash unchanged); a search judge's fresh latch mints no binding entries; per-tick allocations of the
  rules and search parts cut (TickSearch 2798 to 1126 bytes a tick). The benchmark reads the rule, search and arena
  counters, keeps the measured rule sheet per chapter and reports the bytes each frame-thread part allocates. One
  next-member scan over bit words (`BitWords.NextMember`, `NextAbsent`) replaces four copies. The standard gains
  `timers.puck` (a lapsing flag, which can hold a body's drive, and a repeating timer with a cue), which marks' ping
  now uses, and the rules lab (`worlds/debug/labs/rules.puck`) composes ordering, a capped sweep, a fixpoint group,
  the timers and a drive hold. `puck test --reproduce` passes on the rules lab, board-games-stress and chess-tests.
- **Avatar modules** (`jam-avatars`): an avatar module is engine machinery. A world exports its avatars
  (`seatDefaults.avatars`, which the standard player module writes, so the walker and the Moth both export), an
  identity claims one by content key (its identity section's `avatar`, carried in its projection), and a world admits a claimed module through its admit policy
  (`seatDefaults.admit`: `Accept`, `Restyle`, `Substitute`; the standard's accepts up to 2.5 m and 8 m/s) through one
  door, `WorldAvatarInstall`, reached by the authority-only `InstallAvatar` mutation: rows named under the module's
  hash, deduplicated by a marker selector, kits clamped into the speed envelope, a module the validator refuses
  substituted. Installed rows select only the bodies whose identity claims the module, and a body keeps only its own
  avatar's forms resident. The player module compiles a kit several forms name once, the Moth's bell suit is the mech
  suit's form with its own kit and look rather than a copy of its actions, and her jetpack rules read which forms grant
  a jetpack (`formsGranting`) rather than listing suit values.
- **Avatar modules** (`jam-avatars-2`): a seat's character claims an exported avatar with `identity.avatar` (the taped
  `ClaimAvatar` command, which derives the install), and a committed arrival installs what its travellers claim,
  resolved from the host's table of every admitted world's exports and every claimed module (`WorldAvatarModuleTable`).
  The key is a `ContentPin`. The avatar lab (`worlds/debug/labs/avatars.puck` and its visit) carries a walker into the
  Moth's set under a 3 m/s envelope. A rule's fold over a list an authored function computes now evaluates that list,
  so `wearsJetpack` reads `formsGranting` directly, and a rule's `let` of a row name binds its value (the `let-expression`
  pair holds again). Fetching a module from another host and the Moth's own portability remain
  ([H10](hub-and-saves.md#build-order), [open item 16](open-items.md#next)).
- **State solvers** (`jam-solvers`): a rule reading a row that only eases (a dynamics trait) is no longer judged every
  tick, since a rule reads the stored target; a rule reading an advancing clock stands until the clock's read value
  next moves (`StateAdvance.TryNextChange`), so the standard's `camera-on-wall`, `menu-read`, `boot-boost-off` and
  `lab-sky-hold` rest between changes. The search's move reach is word bitsets over `BitWords` instead of
  `BitArray`. The verification runs wait for the lead.
- **Physics and contact** (`jam-physics`): rounded and chamfered cylinders and turned solid screens collide as drawn
  (`FixedCylinderContact`, `WorldColliderSet.ScreenCollider`, `FixedQuaternion.FromBasis`); an unproved field solve
  tries three slabs before it gives up, so a body just clear of a slope is proved clear; the contact kernels' two
  ternary searches are one golden-section `FixedLineSearch`; the standard gains `contact-course.puck`, `rigidPiece`
  and `stillLooks`, and the physics lab (`worlds/debug/labs/physics.puck`) composes them. Headless, the Moth stands on
  every low drum's top whatever its rim.
- **Physics and contact** (`jam-physics-2`): a round side is followed by its core in the rigid solve, so a rolling ball
  keeps its height and load through a step (it read airborne on half its ticks); a rigid body meets static surfaces with
  its volume inset by the contact skin, so its drawn surface rests on the floor rather than 2 cm above it (the crate
  stack's "2 cm" was that, and its load sharing holds within the rest band); a rigid body answers per surface over a
  field collider instead of sweeping; `body.where` reads a rigid body's velocity. A fallen body comes back through the
  standard's `recovery.puck` (the valley's depths, extracted), and the lab's balls roll in a trough instead of off the
  floor's edge, which its authored rolling lever and damping were never meant to stop. The capsule collider law's
  stale v1 frame is fixed. Lab readings and the joint constraint wait for the lead.
- **Client/server** (Steam Machine partner): `puck benchmark serve` stages a pair across a LAN and `--pair-bundle`
  joins it; the stager adds only the arrival kinds a world lacks; the Steam Machine has a device profile (60 fps at
  1920 by 1080, 6 GiB device and 8 GiB host); the build's wire identity derives from every wire source it carries and a seat of another build is refused at the
  peer handshake, once, naming both identities. A Steam Machine seat
  played the whole `gallery-quick` route against a `gallery-root` authority on the RTX 4070. Every correction lands in
  the carriers, every restore is inexact and the authority's clock falls behind the seat's, which the partner's
  prediction lane takes next.
- **Shade edit loop** (`jam-shade`): retired specialized shade units park in a bounded `ContentAddressedLruCache`
  (`ParkedShadeCapacity = 32`) keyed by `SdfShadeKernels.Identity` (cleared on interpreter change and device loss),
  so reverting a shade edit publishes the parked unit at once with no recompile; `SdfWorldTables.HostGlassRevision`
  and `UpdateGlassMaterials` derive glass shade programs and identities per host glass draw's own materials in one
  cached walk (never null) and feed `PrepareShade`'s change key; `SdfShadeHlsl` generates both tiers' `Constant`,
  `Parameter`, `Input` and `Component` arms from one `SpecialOps` table and routes all stage hooks through
  `sdfShadeHeader`, with `ShadeTierEquivalenceTests` extended to execute the real generated HLSL over every shade
  admitted by `gallery-root.puck` and `tree.puck`. Builds, shader regeneration, and the tree-lab edit-and-revert and
  pinned-exposure tier stills wait for the lead.
