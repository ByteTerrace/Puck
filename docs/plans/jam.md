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

## Owner calls, answered

- **Remote play.** Remote players interact with every feature, against the CPU or another player, so the
  gallery's visitor admission grants Control over its stations, tables, terminals and machines, as the
  board-games lab's does (`visitorAdmissionRow(..., controls: gameStationControls(...))`).
- **The debug world.** Its quarantine is never lifted: it is retired by strangling it slowly, so work reachable only
  from a debug-world file (the single-seat tables among it) moves to a home that can be validated.
- **Codex** returns when its quota does; the lanes wait for it rather than routing around it.
- **The shape stations' plain-words copy** (`partner/station-text`, one commit) never landed: the stations' group
  titles, notes and console text in `worlds/debug/shapes.puck` and `shape-station.puck` still read as before
  ("PRIMITIVES", "each primitive at a uniform scale"). The branch is 1,366 commits behind and will not apply; redo it
  against the current files, taking its wording as the draft, then delete the branch.

## Next session, in order

The next lead cuts a new integration branch from the tip of `lead/next` in its own worktree
(`git worktree add -b lead/<name> .claude/worktrees/<name> origin/lead/next`) and works there; `lead/next` is closed
and is deleted once the new branch holds it. Then it works this list in order.

1. **Make `main` green.** `main` now equals `lead/next` (the owner's call) and its release fails at "Compile and
   package .NET payloads": `tests/Puck.World.Presentation.Tests/SessionLeverLawTests.cs` still calls a toon resolver on
   `WorldRenderSettings` that the bake change giving a world's frame settings one builder removed. Fix it, then triage
   the local suite.
   - **Projects that failed in a per-project Release run:**
     - `Puck.Abstractions.Tests` and `Puck.Azure.Tests` (run errors)
     - `Puck.Analyzers.Tests`: `DoorAnalyzerTests.TheCompilerRefusesAReference…`
     - `Puck.Cli.Bench.Tests`
     - `Puck.Cli.Core.Tests`: the GPU lease starts a missing `agents-slim` executable
     - `Puck.Cli.Format.Tests`: MSBuild cannot evaluate a scratch file
     - `Puck.Cli.Gate.Tests`
     - `Puck.Cli.Laws.Tests`
   - **The run stalled** at `Puck.Cli.Laws.Tests` and was stopped, so the projects after it are unrun.

   Push `main` once a bulk window and the release are green.
2. **The AGB firmware becomes wholly ByteTerrace's.** `src/Puck.AdvancedGamingBrick/Firmware/entrypoint.s` adapts
   its exception and IRQ structure from Cult-of-GBA/BIOS, and `math.c` takes its ArcTan coefficients from that
   project's documentation. Rewrite the entry point from GBATEK's documented contract, and derive the coefficients
   from a standard approximation. Then drop the upstream copyright from the firmware `LICENSE`, the file headers and
   the provenance section of the firmware README, and re-run the AGB firmware fixtures. The README and
   `THIRD-PARTY-NOTICES.md` already describe the result, so this lands before `main` moves: until it does, the
   package `LICENSE` and file headers are the notices the inherited code still requires.
3. **Lighting reports and converges truthfully.** These reproduce on the RTX 4070, the RTX 2060 and the Steam Machine.
   - Floor admission never fires: under a device budget below the fixed owners' total, `forced-jobs` stays 0 and
     refusals climb. The refusing owner is `sdf.gpu-work/probe` on the 4070 and `world shadows` on the 2060 and the
     Steam Machine.
   - The irradiance law for the floor passed while the live path failed. Make the law drive the state the live World
     reaches.
   - Settled is reported falsely: about 10 s after a sky change, and throughout a refused budget on the 2060 and the
     Steam Machine. Under refusal the 2060 draws night pure black.
   - A sky change does not render as a fresh boot does. It leaves smeared rainbow streaks on the gallery's roof panels
     and a daylight-bright, warm hall where a fresh boot shows dusk.
   - On the Steam Machine the low-budget shadow lattice does not recover when the budget returns.
   - The gallery never settles at `gallery.time 0.6`, reading `moving-relight-behind` with the day held, on the 2060
     and the Steam Machine.
4. **Exhibit colour and visibility.**
   - A palette slot reached only through a jitter material variant is pruned from the creation's material table. The
     variant's cubes then fall back to an unnamed default material, so `shape-jitter-tumble`'s blue and `shape-jitter`'s
     colours change by display and by boot. The README hero was captured with a temporary hidden shape referencing slot
     4; keep variant-reachable slots instead.
   - `shape-volume-flow` (the jetpack's flow volume) shows only its base from across the nave.
   - A red lighting smear crosses the top-floor wall between the portal frames at morning and evening sun.
5. **Gallery frame time.** The gallery is GPU-bound far over the bar: about 63 ms on the RTX 2060 and 51–61 ms on the
   Steam Machine. Probes, glass and views lead the Steam Machine's timing. The Steam Machine also draws stair-stepped
   sun-shadow edges in the light lab at the default budget.
6. **Native capture for showcase clips.** Recording the net-button shot found these gaps:
   - `capture.start` stamps frames by the wall clock. The gallery ran at about 21 FPS under capture's synchronous
     readback, so clips stutter. A smooth clip needs the recording document's `Sim` clock with presentation locked to
     ticks, which `capture.start` cannot select.
   - The shipped `src/Puck.World/Assets/recordings/default.recording.json`:
     - arms microphone and loopback audio by default, which records a player's mic without asking;
     - burns in a "CAPTURE ONLY" label and a timecode.

     A showcase take needs a clean document chosen at the command, not an edited asset.
   - `gallery/toybox.puck`'s `toyboxAttention` (40 m) suspends the cabinets across the hall from the time puzzle,
     so a shot there shows dark screens; 60 m covers the hall.
   - The capture flow (pin the start key, park the body, release the pin as the shot fires) is worth a `cinematic`
     helper so a take is one command.
7. **State exposure for the table work: review and merge two Antigravity lanes.** Both handed back unreviewed and
   unmerged, and wait on origin.
   - `lane/agy-odds` builds exact outcome odds (generating functions over the number-theoretic transform), a
     proven-bound multiset fingerprint, closed-form chance folding in the search, `worlds/standard/chance-tables.puck`
     and `worlds/debug/labs/odds.puck`.
   - `lane/agy-state-windows` is stacked on it. It adds windowed aggregate rows over `SlidingAggregate`, evenly spread
     draws and a spread shuffle, `simplestFraction`/`simplestRatio`, and a chance lab. The two merge together.
   - Constraint solving (`BooleanSatisfiability`) is designed with the first puzzle-style table. Event-stream patterns
     and set sketches (`BottomKSketch`) wait for a consumer.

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
