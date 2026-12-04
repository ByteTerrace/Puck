# Render-graph runtime contracts

These five invariants govern the frame-graph runtime (`RenderGraphRuntime` and
its partials in `src/Puck.Shaders/Graph`, `ShaderPipelineRenderNode*.cs`, the
scheduling types in `src/Puck.Hosting/Graph`) and every package, producer and
host that feeds it. A change to the runtime keeps each one, and a review of such
a change hunts each one's violations. Each section states the rule, how the code
holds it, the laws that pin it, and where the code is weaker than the rule. The
mechanism detail stays in [Frame graphs](../../../../docs/reference/shaders.md#frame-graphs); this file
does not repeat it.

## 1. Image lifetime is leased per image and per reader

**Rule.** An image is disposed only after its owner has dropped it and every
submission that reads it has completed. Each reader holds its own lease from
the moment it binds the image until the fence of the submission that read it,
and each lease retires exactly once.

**How the code holds it.**

- An external or sampled image reaches a pass as a `GpuImageLease`
  (`src/Puck.Hosting/GpuImageLease.cs`). A recording holds it in its frame
  slot's `LeaseRetireList` (`Hold`, `MoveTo`, `RetireAll`), which retires it
  after that slot's fence.
- A node's own published image (a `HeldResource` in
  `ShaderPipelineRenderNode.Retirement.cs`) is disposed at the fence of the
  submission made `RetirementLag` (2) submissions after it stopped being
  published. A replaced graph is retired once the queue finishes the node's
  latest submission, never through a device drain. `GpuRetirementQueue` keys those
  objects on the node's submission count; `WaitSlot` advances its completed count
  before a slot fence can be reused. Publications wait separately: an installed
  borrowed owner can take over the exact allocation, or a displaced publication
  waits for the reader lag or a completion notification held by the frame's final
  submitter. Retired graphs never retain reusable fences. An instance a
  reconfiguration retires, and the graph of an instance nothing names, wait for
  the latest submission of the first frame rendered after they left, which the
  frame's last submitter holds a notification for
  (`RenderGraphRuntime.Retiring.cs`); an unnamed instance named again first
  keeps its graph.
- At reconfiguration, a producer removed while a kept consumer still reads it
  is held whole (`RetiredProducer`, counted in `RetiredProducers`) until the
  consumer's replacement installs, and `ShaderPipelineRenderNode.HoldBinding`
  holds a binding's lease.

**Laws.** `RenderGraphRuntimeLawTests.Leases`
(`ALeaseARecordingHoldsRetiresAfterItsFrameSlotsFence`),
`ShaderPipelineRenderNodeLawTests` (retirement and disposal counts),
`RenderGraphRuntimeLawTests.Reconfigure`.

**Where the code is weaker.** The runtime wraps owned images in `GpuImageLeases` and
leases each consumer, capture and display read (`RenderGraphRuntime.Leases.cs`). An
owner's retirement lag therefore does not replace reader lifetime protection. A node
used outside that runtime still needs its host to supply equivalent reader ownership.
`GpuImageLease.Retire` invokes its callback directly; table-issued leases use a generation
to reject repeated retirement, while other callbacks still depend on their holder's discipline.

**Violations to hunt.** An image disposed or overwritten while a submission
that reads it is pending: a paused or slow reader, a capture, the display after
present when no submission follows, a swapchain resize, device loss and
teardown order. A lease never retired: a frame slot whose submission is never
made, a cancelled capture, a reconfiguration in the middle of a capture. A
lease retired twice. A steady frame that allocates lease bookkeeping.

**A frame's submissions reach the queue as one batch.** `RenderGraphRuntime`
opens a batch around its renders (`IGpuQueueSubmitter.BeginBatch`,
`FlushBatch`). Both backends defer through one implementation,
`GpuSubmissionBatch<TEntry>` with its fences' shared states in
`GpuBatchedSubmissionFence`: the nodes' submissions reach the queue in one
`vkQueueSubmit` or one `ExecuteCommandLists`, and every fence of a hand-over
answers from its last fenced submission's signal. A fence proves its own
submission and every submission before it, never one made after it: a lease, a
retirement or a readback is keyed on the fence of the submission that last uses
what it guards, never on an earlier fence that happens to share a hand-over.
Fenced submissions whose category answers from its own signal
(`GpuQueueWork.OwnsSignal`: background jobs and uploads) deferred ahead of
frame work take a hand-over of their own (`GpuSubmissionBatch.Admit`, cause
`own-signal`), so their fences, and any deferred before them, answer before
the frame's renders finish. A residency's upload relies on it: the next upload
waits on the previous one's fence before rewriting a ring slot
(`SdfWorldTables.SubmitUpload`), and that wait must not reach the frame just
handed to the GPU, or the frame thread and the GPU take turns. Because one batch can reach the queue
in several hand-overs, code acting for a deferred submission after the flush
asks that submission's own fence whether it reached the queue
(`IGpuSubmissionFence.ReachedQueue`), never whether the flush succeeded. A node
rendered inside the batch commits its frame (history cursors, initialization,
publication) while its submission is deferred; those commits stand only once
`ShaderPipelineRenderNode.SettleHandOver` finds the submission reached the
queue. The runtime settles every node it rendered after the flush
(`RenderGraphRuntime.SettleHandOvers`), and the node settles itself at the start
of its next frame, before an install and when an abandoned slot's wait reports
it. A submission that never reached the queue rolls the frame back to its
recording checkpoint (cursors, instance states, content versions,
initialization, and the frame counter a graphics history writer's framebuffer
ring is indexed by), withdraws its publication and ends its export unwritten. A
new commit made for a deferred submission belongs in that checkpoint, or it
outlives a failed hand-over. Anything
that must see deferred work first splits the batch (the deferred work goes to the
queue and the batch stays open): a wait on a deferred fence, `SubmitAndWait`, the
device's wait for idle, an external wait on Direct3D 12, and every other native
queue operation (an upload, a readback, an export's signal, a release's drain,
presentation), which reads the queue through its one door:
`DirectXDeviceContext.CommandQueueHandle` or `VulkanLogicalDevice.GraphicsQueue`
and `PresentQueue` (a queue family alone is `GraphicsQueueFamilyIndex`, which
splits nothing). A new path that keeps its own copy of the queue gets around that
door. A batch owner whose submit failed before it was armed is abandoned, so its
fences report nothing outstanding instead of waiting on a signal nothing queued.
Direct3D 12 uses enhanced buffer barriers independent of decay, and its image
barriers take the caller-stated layout.
An alias of an abandoned, unarmed owner never reads or waits on that owner's
native fence. Disposing a deferred or armed fence first waits through the same
shared fence state, so disposal cannot announce completion ahead of GPU work or
free a signal a later split still needs. Device loss during disposal is retained
for aliases of that generation, rather than reported as successful completion.
`GpuSubmissionBatchLawTests` holds these failure and disposal interleavings;
the Direct3D 12 WARP and Vulkan recording-driver batch laws hold empty fenced
submissions and empty `SubmitAndWait` boundaries. The latter drains earlier work
on both backends, even with no new command buffers. An external wait whose fence
already reached its value is dropped before it can split anything
(`GpuExternalWait.IsReached`); `world.counters gpu.queue` names every split's
cause.

**A node's frame is one record job.** `ShaderPipelineRenderNode.BeginFrame` runs
`PrepareFrame` on the frame thread (the slot's fence wait, lease and region
binding, the cadence checkpoint, each package pass's
`IRenderGraphPackageRecorder.PrepareRecord`), `RecordPendingFrame` runs
`RecordFrame` (the slot's lists) on whichever thread the runtime's fork gives it,
and `EndFrame` runs `CommitFrame` on the frame thread (submission, history
commit, publication, readbacks, export completion); `ProduceFrame` takes the
three in a row, and `AbandonFrame` gives up a frame another instance's failure
ended first. The slot's lists
belong to one recording from `BeginFrameCommands` until `SubmitCounted` hands
them over or `AbandonRecording` gives them up; every path that records into
them (a frame, a re-presented selection, a capture pin) passes those two doors,
and a second begin while one is active throws. A recording that fails before its
submission is abandoned: its open lists are ended (or their pool replaced) so
the slot's next begin can reset them, the cadence rolls back, the frame's held
leases retire unsampled, nothing is published or captured, and the instance is
refused with `LastRecordError` until a later recording commits. A device loss
still propagates to the host's recovery. `gpu.faults record <n>` fails the nth
recording partway through its list to exercise this.

**A package's shared frame work precedes every record job.** Once the frame is
scheduled, inside its batch and before any node renders, the runtime asks the
factory of every package pass of every scheduled render to prepare it
(`IRenderGraphPackageFactory.PrepareRender`, `RenderGraphRuntime.PackagesPrepareRenders`);
a render a held capture withholds is skipped. The SDF factories stage the
residency there (`SdfWorldResidency.Stage`): the frame's upload, including its
wait on the previous upload's fence, and the background pump after it. `Stage`
is the one place the upload is submitted, latched once a frame; recorders read
the staged tables through `SdfWorldResidency.Staged`, which stages and counts a
`late-stagings` (in `world.residency`) only for a residency the preparation did
not reach, such as a graph installed during the frame with a package the
schedule did not name. `render.record.packages-microseconds` times the
preparation apart from the jobs.

**A frame's record jobs run in one fork.** `RenderGraphRuntime.RenderWaves`
prepares every render on the frame thread in schedule order, forks all their
recordings as one `JobClass.Frame` fork, and commits them on the frame thread in
schedule order. A graph node whose frame will record reserves, as it is prepared,
exactly what its commit will publish (`RenderGraphRuntime.ReserveOutput`,
`ShaderPipelineRenderNode.ReserveOutputs`), so a consumer later in the schedule
binds that reservation and records beside its producer. A reservation predicts a
package pass's stand-in outcome from its last, a buffer's content identity as
standing and the submission as the next. The commit loop is the one door for the
reservation's invariant: a consumer submits only if every reservation it bound held
(`HoldsReservations`); otherwise it is abandoned (`render.record.invalidated`),
keeps its last good output, and its own consumers are abandoned in turn. Every
read of another instance's output for a binding names its consumer to
`OutputAt` or `Resolve`, or notes the read itself (`NoteReservedRead`); a new
binding path that does not is the one way around the door. A read starts a later
wave only when its consumer submits as it is prepared (an external producer, a
paused node) or its producer publishes history (`PlanWaves`). A lighting source
the views of its residency read while recording (the sky environment, the screen
emission) records its classification as it records
(`SdfWorldTables.RecordSkyEnvironment`), which those views, recorded after it on
the same thread, read (`SdfWorldPasses.SourceTaintOf`). `gpu.faults record <n>`
fails one recording; its dependents count `invalidated` that frame.
The invariant is that a recording reads and writes only its own instance and the
recording domains its passes name (`IRenderGraphPackageRecorder.RecordingDomain`:
an SDF recorder its view's residency, a self-contained recorder itself, any other
its package factory; `ShaderPipelineRenderNode.AddRecordingDomains` adds the
host buffer regions bound to the instance). One door holds it:
`RenderGraphRuntime.RecordWave` groups the jobs that share a domain, and a group
records on one thread in schedule order. Whatever a recording would change
beyond that is changed in `PrepareRecord` on the frame thread (an SDF view
followed, its residency begun and staged late, `SdfWorldPasses.PrepareRecord`);
a residency's upload (`SdfWorldResidency.SubmitOnce`) and an SDF view's
resolution or follow (`SdfWorldPasses.Refresh`, `Follow`) refuse to run inside a
partition, so a recorder that misses its preparation fails its recording by name
instead of racing. A recorder that shares state it does not name is caught only by
review. `render.record` counts `waves`, `partitions`, `jobs.worker`,
`passes.worker` and `lists`.

**Residencies pack and upload side by side.** Before the frame is scheduled,
every residency a reader or the minimum captured packs as a partition of one
`JobClass.Frame` fork (`SdfWorldPasses.ReadsPrepared`), and once it is
scheduled the uploads of the residencies it renders record as a second such
fork (`SdfWorldPasses.RendersScheduled`). Each is three steps: the first on the
frame thread (`SdfWorldResidency.BeginPack`, which asks the host for the
screens' sources, surfaces, decals and texts and uploads a changed program;
`BeginStage`, which waits the previous upload's fence and takes the ring slot),
the middle on whichever thread holds the residency (`RunPack`, `RecordStage`),
and the last on the frame thread again (`EndPack`; `QueueStage` and `EndStage`, which queue every upload of the
frame, hand them to the queue in one execute and only then publish each, `SdfWorldTables.PublishUpload` refusing an
upload still deferred). The host's pack runs its middle step on a lane of its own beside the readers' rounds
(`SdfWorldResidency.PackAhead`), and every member of the residency that steps its frame or reads pack state joins
it first (`JoinPack`).
The invariant is that a middle step reads and writes only its own residency,
that residency's tables, bake, lighting and exposures, the frame it packs and
the device. It holds because everything that reads the host or another
residency sits in the first step; a new step that does belongs there, and
nothing but review catches one that is put in the middle. A frame that locks
presentation to a tick, converges its lighting or is withheld keeps all three
steps on the frame thread (`SdfWorldResidency.PacksBeside`, `BeginStage`).
`world.counters sdf.captures` counts the residencies packed and uploaded beside
others and those a worker took
([the plan](../../../../docs/plans/frame-production.md)).

**A node's passes are decided in order and emitted side by side.** A recording
walks its passes once, in order (`ShaderPipelineRenderNode.RecordPasses`): every
skip, stand, cadence step, barrier-tracker move, ledger pass, history cursor,
alias and readback arming is decided there, and a pass whose recorder is an
`IRenderGraphPackageEmitter` is decided (`Decide`: its pass block, everything a
later pass or the commit reads) and queued, while every other pass records into
the frame's current serial list. Once the walk ends, each run of queued passes is
cut into lanes by last frame's emission times, and each lane emits its passes into
a list of its own (`ShaderPipelineRenderNode.EmitLane`) as the second fork of the
wave (`RenderGraphRuntime.EmitWave`), which runs every recording's lanes side by
side, domains notwithstanding. The lists are submitted in the walk's order, so the
queue sees passes in pass order. A lane reads only what the walk captured for it
(resolved barrier targets, a copy of the pass block) and the recorder's own state;
the ledger counts its calls under its pass (`GpuWorkLedger.EnterLane`). Each list
after a slot's first takes the slot's next pool (`FrameSlot.Lists`), so every
list in flight has its own allocator, reset only after `WaitSlot`. The walk is
serial (one lane, every pass in order) on a frame that initializes storage, and
outside a runtime with a multi-thread pool unless the frame leaves its run to a
joint (below). `SdfWorldPassRecorder` is the emitter
today; `render.record` counts `lanes` and `passes.emitted`, and
`pipeline.inspect <instance>` prints a node's `last-walk-us`, `last-lanes` and
`last-longest-piece-us`. `gpu.faults record <n>` takes its count as each node
prepares its frame on the frame thread (`GpuCreationFaults.TakeRecordingDue`), so
the recording it fails is the same whatever runs side by side.

**Independent instances' runs are emitted as one joint.** Barriers are
queue-wide on both backends (a D3D12 enhanced barrier and a Vulkan pipeline
barrier both wait on every earlier command of their sync scope), so view
instances that each submit their own lists run in series, and a small view's
passes, each held to its latency floor by its few groups, never overlap another
view's. In a runtime, a recording whose walk queued exactly one run leaves it to
a joint (`ShaderPipelineRenderNode.LeaveRunToJoint`): its head (region copies and
serial passes before the run) and its tail are its own lists, and the run waits.
`RenderGraphRuntime.PlanJoints` groups a wave's consecutive jobs (schedule order)
that left a run into joints, and `EmitJointAt` emits each at its first member's
commit, over the members whose reservations held. The joint's leader (its first
member) cuts the members' stages into lanes of its own slot's lists, and each lane
emits a stage at a time (`ShaderPipelineRenderNode.EmitStages`): every member's
barriers of the stage as one barrier run, then every member's pass of the stage,
then their readbacks. Each member's own commands keep their order; what changes
is that no member's barrier separates another member's passes of a stage. The
leader's submission carries every member's head, the joint's lists and its own
tail, with every member's lease waits (`SpliceJoint`, `AddFrameWaits`); each other
member submits its tail with its own fence, after the leader's, so its fence
proves its head and stages and the leader's slot fence proves the joint's lists.

The invariant has two halves. *What orders two instances:* a joint holds only
consecutive jobs of one wave none of which reads another's output, at any frame,
in either direction, by the set's declared edges (`RenderGraphInstanceSet.Reads`)
and the reservations each frame bound (`RenderGraphRuntime.ReadsAny`). A view
that reads another this frame comes after it in the schedule (in its wave,
through a reservation, or a later one), so the edge closes the producer's joint
before the reader and the reader's own joint or commit submits after it; a job
outside a joint never sits between its members, so nothing but the members move
past each other. *What stops a write-after-read hazard between
interleaved instances:* the same edge rule, previous-frame edges included, so a
member never writes what another member reads in a shared stage, and the
members' other GPU state is their own or read-only within the frame (a
residency's staged tables and world shadows, written by its upload before any
view). A package that writes state two instances share without a declared edge
breaks the invariant, and only review catches it
([hazards](../../../../docs/development/hazards.md#silent-invariants)). A lane
that fails fails every member (`SettleJoint`), so a joint reaches the queue whole
or not at all; a joined run no joint claimed is emitted by its own node at
`EndFrame` as a joint of one; and a member abandoned after its leader submitted
waits the leader's fence before its slot's lists can be reset (`AwaitCarrier`). Because every member's opening timestamp of a
stage precedes the stage's passes, `world.gpu-timing` shows a member's pass from
where its stage starts, overlapping its neighbours', rather than from where the
previous instance ended. `render.record` counts `joints` and `joints.members`.

## 2. Nothing resolves silently to nothing

**Rule.** A read, alias, package, source or capture that cannot be served
either refuses by name, with a code and a message naming the instance, pass,
input or producer, or binds a stand-in that is recorded and reported. It never
yields an empty, default or stale result that the frame presents as success.

**How the code holds it.**

- `RenderGraphInstanceSet.TryCreate` refuses an invalid set with a
  `RenderGraphInstanceRefusal` whose code is a `RenderGraphInstanceRefusalCode`.
- `RenderGraphRuntime.TryReconfigure` refuses with a
  `RenderGraphRuntimeRefusal` whose code is a `RenderGraphRuntimeRefusalCode`
  (`GraphCount`, `Root`, `OutputKind`, `PackageUnserved`, `InputVersion`,
  `InputProducer`, `InputKind`, `InputSize`, `ExternalProducer`,
  `StandingChain`, `MutableInput`, `InputOutput`, `TransferInput`).
- At frame time, an image input whose producer has no output binds a
  transparent-black stand-in (`RenderGraphRuntime.Bind`,
  `RenderGraphRuntime.StandIns.cs`), recorded per instance. A capture waits on
  that instance, and `RenderGraphRuntime.UnservedCaptureReasonOf` names the
  producer. A buffer input with no output does not render.
- A package pass that draws nothing publishes its input in its output's place
  only where that is sound; otherwise `ShaderPipelineRenderNode.AliasRefusalOf`
  refuses it by name.
- A pipeline source with no stored package and no compiler is refused as
  `SHADERPKG_ABSENT` (`ShaderSourceClosure`), beside the other `SHADERPKG_*`
  codes.
- `SdfWorldResidency.NotReadyReason` names a pending build or a refused table
  build.

- The withdrawal reset (`RenderGraphRuntime.Withdrawal.cs`,
  `ShaderPipelineRenderNode.Withdrawal.cs`): each node unions the label of
  everything it stores (each committed frame's binding label, its capture
  pin's source, a re-presented selection), and at the frame's latch, before
  anything schedules, a node whose retained label the latch refuses drops its
  publication, uninitializes its stored contents and cadence, and advances its
  `Generation`. Only that reset advances it. A reader's binding label already
  carries its producers' spans, so no edge walk is needed: every reader of a
  cut picture resets itself. The runtime then forgets the node's outputs and
  calls `IRenderGraphPackageFactory.DropGeneration`; package state is stamped
  with the generation it was made under (`RenderGraphPackageRecorderContext.Generation`,
  `RenderGraphSlotResults`, `SdfWorldPasses`' per-instance entry) and fails
  closed when the stamp is stale. A host narrows a view by changing its route
  (`IRenderGraphInstances.SetRoute`, from `WorldViewGraphHost.BindAccess`); a
  label it can no longer satisfy resets the instance. Copies that leave the
  graph are labelled where they are read: shared lighting binds neutral until
  an allowed reduction is submitted (`SdfWorldTables.SettleLightingPublications`),
  an export slot carries its frame's label to the probes that read it
  (`IShaderPipelineOutputExport.EndWrite`), and a comparison hold carries its
  capture's (`FrameCaptureResult.Label`, `WorldFrameComparison.Seat`). A
  picture a viewer is no longer allowed is a trust boundary, and only an
  adversarial review sees a path around these doors (an external producer's
  own output).
- Beside the withdrawal, every image and buffer that moves between owners
  carries a `DeliveryLabel` (unclassified, public, or a set of
  `DeliverySpan`s, with the capture taint as `DeliveryLabel.External`), and its
  handle is read only through `TryRead` at the frame's `DeliveryLatch`, which
  `RenderGraphRuntimeNode` captures once a frame before the host prepares it
  (`FrameContext.Latch`). Binding an unclassified value throws. Output records
  are private to `RenderGraphRuntime`'s `OutputRecords` and written only by
  `RememberOutput`; a record carries its node's published label, which is the
  instance's route (`IRenderGraphInstances.SetRoute`, which the World sets
  from each view's access and mirror spans) and every label the node bound
  when it committed that frame, and no reader is given one whose span ended.
  A frame presented again without rendering keeps the label it was made
  under. A node replaces an ended
  binding with the stand-in when it next records
  (`ShaderPipelineRenderNode.ValidateBindingsForRecord`). A new producer or
  recorder that wraps a handle it read in a fresh label, or mints a public
  label for content that is not public, is outside what the types can see
  (the memo's review-only items,
  [the withdrawal chokepoint](../../../../docs/plans/disclosure/withdrawal-chokepoint.md#what-stays-review-only)).

**Laws.** `RenderGraphRuntimeLawTests.Lifetime`
(`ACaptureNoRootOutputServesIsRefusedByNameAndThenDropped`),
`RenderGraphRuntimeLawTests.Alias`
(`APassWhoseOutputAnotherPassReadsIsRefusedByNameWhenItDrawsNothing`,
`AnOutputCannotStandForAPreviousFrameInputAndIsRefusedByName`),
`RenderGraphRuntimeLawTests.UnboundReads`, `RenderGraphRuntimeLawTests.Withdrawal`
(the carrying value, the held binding and the latch).

**Violations to hunt.** A path that returns null, empty or a default handle and
lets the frame present; a stand-in bound without being recorded; a refusal
whose message omits the name a reader needs; a released, retired or withdrawn
producer whose readers still bind its last image; a reader of a binding the
runtime does not record (a new door around `RecordedAt`), which a withdrawal
cannot reach; a package recorder that binds a buffer
port by its version name and leaves a name it does not map on the dummy. A
preserving forward version (`PreservesPredecessor`) reaches a recorder's
context under its storage root's name, not its own, so a recorder that maps
only the forward's name binds the dummy and reads zeros
(`SdfWorldPassRecorder.ReadMemberOf` maps both of the shade bins' names).

## 3. A capture's pixels are pinned or copied

**Rule.** A capture reads pixels that cannot change before its readback
completes: the image of the frame it was served from, held by the node that
rendered it until the readback finishes, or a copy into an image the capturing
node owns. A capture never reads a handle that a later frame of another
instance can overwrite.

**How the code holds it.** `ShaderPipelineRenderNode.CaptureIfPending` reads the
node's own last surface, which the node's retirement rule (§1) holds. The
runtime forwards a capture to a node only when the node is ready, the
instance read no stand-in or tainted input, and each same-frame input is current
under the completion rules (§4). An input still rebuilding holds the request;
a permanently refused input fails it by name. Paused and other deliberately
standing completed inputs remain eligible. A capture waits while a preview
builds, while the root has not yet presented at the requested extent
(`ShownAtItsExtent`), and while its readback encoder (`SurfaceEncoder`) builds. Both
rendered hosts hold their clock at an armed, unserved capture, and the scheduler
refuses it as `unserved` when the hold budget runs out (`WorldCaptureScheduler.BuildHoldBudgetSeconds`
while the world is not ready, `HoldBudgetSeconds` once it is). A root frame that drew
nothing captures its input version in that version's layout.

**Laws.** `WorldCaptureHoldLawTests`
(`NoTickIsSteppedWhileACaptureIsArmedAndUnservedOffscreen`),
`WorldPipelineResizedWaitLawTests`
(`AResizedWaitHoldsUntilTheGraphAtTheNewExtentInstallsPausedOrRunning`),
`RenderGraphRuntimeLawTests.RootCapture`,
`RenderGraphRuntimeLawTests.CompletionCapture`,
`RenderGraphRuntimeLawTests.UnboundReads`
(`ACaptureWaitsForAScheduledUnboundScreenReadToHaveAnOutput`),
`RenderGraphRuntimeLawTests.Alias`
(`ARootCaptureOfAFrameThatDrewNothingReadsTheInputVersionInItsLayout`).

A presented capture (`FrameCaptureMode.Presented`,
`RenderGraphRuntime.Presented.cs`) is the one capture no node serves: the
runtime keeps it, forwards it nowhere, begins no convergence and holds no
residency frame, and after each frame's renders and batch flush reads back the
captured instance's latest output resolved through what it stands for, the
image `ProduceFrame` hands the display, through that instance's node
(`ShaderPipelineRenderNode.TryReadPresented`). The readback waits for the GPU,
so the image cannot change under it. A frame on which `ReasonOf` names a reason
or the output is tainted is skipped, never read, and the burst's presentation
indices show the gap. It skips, besides, the renders retained state it had
discarded needs to converge again (`SdfWorldPackage.ConvergedRenders`, below; a settled capture converges over them instead, `RenderGraphRuntime.AwaitDiscardedState`), so
the burst reads the steady image. It counts as pending (`PendingCapturePath`) until its
last PNG is written, so the capture gate fills, capture frames re-render
tainted instances and `world.wait captures` fences the files, but not as
holding (`HoldsPresentation`), so the presenter does not pin interpolation and
the capture scheduler holds no clock for it. A `CaptureRequestSlot` refuses to
arm one.

**Every capture can complete over retained external content.** Retained package
state can hold external pixels that no fill replaces by itself: a temporal
history blends what it read into every later render, and a lighting source
(the sky environment's projection, the screen emission's reduction) stands
until something records it again. On every capture frame of a capture still
to be served, settled or presented, before anything renders, the capture-frame
walk asks every package of every instance the capture reads to discard such
state (`IRenderGraphPackageFactory.DiscardTaintedState`,
`RenderGraphRuntime.DiscardCaptureTaint`): `SdfWorldPasses` resets tainted
history (§5) and has tainted lighting sources derived again from the fills on
their next recording (`SdfWorldTables.ProjectTaintedSourcesAgain`), which
stand reported as tainted until then. Because it runs every frame, taint that
comes back (a source a frame late, a reload, a lights change) is discarded
again rather than holding the capture. A read the capture frame cannot render
again is withheld instead (`RenderGraphRuntime.Withholds`): a previous-frame
read, and a read of an instance the frame does not render, such as a portal's
innermost level that nothing shown reaches and that its outer level reads only
as a screen source; on a capture frame its tainted latest output binds nothing
(a stand-in, or an unbound screen), so a stale image from before the capture
armed can hold no capture
(`RenderGraphRuntimeLawTests.ACaptureWithholdsAnUnrenderedTaintedScreenSourceAndCompletes`).
A capture still waiting names the state
in its reason (`IRenderGraphPackageFactory.TaintOf`, followed through the
instances that passed it on), so `world.wait ready` says what holds it. The SDF
package tells a views render that itself read external content this frame
(`the latest views render, which read …`, naming the lighting source or the
read instance) from history carrying an earlier read (`the temporal history,
which read …`): the first is a source the fills do not reach, which no discard
can cure, the second what the discard restarts. The glass fragment
(`SdfWorldPackage.WithGlass`) keeps the same taint and discard
(`SdfPassCaptureLawTests.ACaptureOfTheGlassFragmentDiscardsTaintedHistoryAndCompletes`).

`RenderGraphRuntime.OfferCaptureSource` offers an aliased output under its own
lease. A node serving it without rendering copies it before readback
(`ShaderPipelineRenderNode.CapturePin.cs`); a node that renders releases the
offer and captures its new output.

**Violations to hunt.** A capture served from an image a later frame
overwrites; a capture served at the wrong extent or from a frame of another
tick; a capture that waits forever on a condition no frame can clear.

## 4. Render completion is Rendered, NotYetRenderable or Refused

**Rule.** A frame's outcome is one of three. *Rendered*: the image shows this
frame's scheduled work. *Not yet renderable*: a condition that waiting ends,
such as a cold build or a pending upload. *Refused*: a condition no wait ends,
such as a refused package or build, a source that has ended, or a view with no
camera. A permanent condition is always refused, so a host that waits on "not
yet" never waits forever, and a refused frame names its reason.

**How the code holds it.** `IRenderRoot.ProduceFrame` returns a `RootFrame`: the
surface and a `FrameRender` whose `FrameCompletion` is `Rendered`,
`NotYetRenderable` or `Refused`, with a reason naming what waits or refused. The
runtime reads it from `RenderGraphRuntime.Render`: the root is rendered only
when it rendered and every instance it reads within the frame did too (a
previous-frame read, a refresh divisor, an unchanged view or a paused node
stands on purpose). `MarkUnproduced` (`RenderGraphRuntime.Completion.cs`) is the
one place a graph instance's refusal becomes `Refused` (a package's
`RefusalOf`, a refused build, a missing graph); every other unproduced instance
is waiting. A producer or an upload answers the same three ways
(`MarkProduction`), and a waiting or refused producer holds or refuses every
instance that reads it within the frame, up to the root. An external source
(`WorldImageFeedProducer`: a desktop capture, a camera, a probe) whose feed has
no image of its own therefore answers as its capture fill does
(`WorldCaptureGate.FillsFeed`), showing the fill instead, so a minimized or
closed window never holds the World's frame, readiness or captures; the fill
waits only while it converts. An uploaded source whose producer is not running
(`IRenderGraphSourceUpload.IsAbsent`, a machine that was refused at boot or
names no running machine) is the same defined outcome: the instance is current
with no output, its readers draw their stand-in and the screen draws the
producer's own not-running state, so a world on a machine without a machine's
toolchain is ready (`AnAbsentUploadHoldsNoReaderIncomplete`); a refused upload
that is not absent (a producer fault) still refuses its readers. The offscreen host paces by `HostPacing.OneTickPerFrame` and
`FixedStepPump.TryStep`, steps the next tick only once the root reports the
frame rendered, and holds the tick (composing it again, stepping none) while it
is not yet renderable; a refused frame releases the tick. Both rendered hosts
also hold their clock at an armed, unserved capture.

**Laws.** `RenderGraphRuntimeLawTests.Completion`, `OffscreenBoundaryLawTests`,
`WorldCaptureHoldLawTests`,
`WorldCaptureFillLawTests.AnExternalSourceWithNoImageShowsItsFillAndNeverHoldsTheRoot`,
`RenderGraphRuntimeLawTests.AnAbsentUploadHoldsNoReaderIncomplete` and `SdfPipelineBuildLivenessLawTests` (the pump never
blocks on pipeline creation).

**Where the code is weaker.** The classification is only as good as each
condition's classifier: a new condition that is permanent but reported as
waiting holds an offscreen tick, and an armed capture's hold budget is then the
only backstop. A change that adds a condition classifies it by whether a wait
can end it.

**Violations to hunt.** A permanent condition reported as waiting: a source
with no frames, a disabled view, a portal past its nesting limit, a world with
no camera, a capture feed that ended. A live external source, which may never
deliver a frame, answering anything but its fill's answer while it has no
image. A "rendered" result carrying an older
tick's image. Commands landing on a different tick when a host holds or
retries a frame.

## 5. History epochs reset only for unseen views, never for cadence gaps

**Rule.** Temporal history (accumulated samples, reprojected frames) resets when
its previous samples are wrong for this view: a cut, a binding change, an
output extent or reconstruction ceiling change, an enable or debug toggle, a pose the view did
not render, a view shown again after it went unseen, or samples holding external
content the capture gate did not fill when a capture must read the view (a
settled capture's convergence and a presented capture's discard, §3). A gap the view's
cadence scheduled (a refresh divisor, a standing consumer, a budget skip) is
continuity and never resets history.

Every render-graph history resource follows one successful-write rule. A
previous-frame read creates no writer demand, including a P11 self-reference.
A slot advances only when its writer records and submits successfully; a
failed or skipped write leaves the preceding history intact. Device loss
discards the ring and starts with no history. Publication and export remain
allowed, and a failure in an export handoff after submission keeps the
committed write. No consumer uses a private advancement mode.

**How the code holds it.** `SdfTemporalHistory` (`src/Puck.SdfVm`) continues
history while `Continues(epoch, previousPoses)` holds: the frame's
`SdfTemporalEpoch` (`Binding`, `Cut`, `Width`, `Height`, `Ceiling`, `Enabled`,
`Debug`, `Temporal`, `Unread`) equals the last one, and the previous poses are the ones the instance
last rendered. Any difference resets the epoch. A frame gap with an unchanged
epoch and unchanged poses continues it. `SdfWorldPasses.EpochOf` sets `Enabled`
while the view resolves temporally or a capture converges. The runtime counts
only frames outside displayed outputs, including held consumer outputs, in
`Unread`. A dynamic render-grid change restarts settling without discarding
the history ring. `ShaderPipelineRenderNode` reserves a ring instance for a
recording writer and commits its cursor at submission; its recovery restores
the existing access tracker on failure. `IRenderGraphPackageRecorder.Submitted`
commits the temporal sample metadata, and only once the frame's submission
reached the queue: a submission the frame's batch defers commits when its
hand-over takes it, and one that never ran commits nothing
(`ShaderPipelineRenderNode.CommitPackages` is the one caller), since a
package's commits have no checkpoint to roll back. `SdfResolveRecorder` caches history
descriptors by their bound handles as well as their slot and tables.
`SdfWorldPasses` marks an instance's history tainted when a views render read
an unfilled external source or tainted history (`SubmittedTaint`), and
`DiscardTaintedState` resets only such history: a settled capture's
`BeginConvergence` and every capture frame call it (§3), and clean history
keeps its samples. The window shows the reset as one period of reconvergence
(a single-sample image refining over eight frames) of a view that had an
external screen in it, while that screen shows its capture fill.

**Laws.** `SdfPassTemporalLawTests`, the runtime's convergence laws,
`RenderGraphRuntimeLawTests.RetainedCapture` and
`RenderGraphSchedulerLawTests.History`.

**Verification boundary.** CPU laws hold scheduling, cursor recovery and
submission callbacks on a fake device. Nothing automated holds the backend
recordings and pixels while the temporal and device-loss canaries are
quarantined and no parity world exists; a change here shows its backends'
captures.

**Violations to hunt.** History reset every refresh period by a divisor (the
view never converges); history kept across a cut, a crossing into another
residency, a resize, or a return to view; a counter that overflows or never
resets; a reconfiguration that loses or keeps the count wrongly.
Also hunt a history read that demands its writer, a cursor moved by a skipped
or refused submission, temporal metadata committed during recording, and a
cached descriptor that still names a submission slot's former history.
