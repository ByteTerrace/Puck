# Leases, leaks and the custody model check

The lead's procedures for GPU and heavy leases, leak hunts and the companion custody model check.
[SKILL.md](../SKILL.md) holds the landing bar, flake or failure, build before test and the CLI copy
rule; a lane runs none of this.

## The companion custody model check

`CompanionCustodyModelLawTests` (`tests/Puck.World.Protocol.Tests`) is the
executable model of the companion custody protocol
([the specification](../../../../docs/plans/companion-redesign.md#8-the-model)). Its
named traces and small scopes run with the ordinary suite; its large scopes
(over about 100,000 states each, several minutes by machine load and a few hundred megabytes in
all) are explicit tests carrying `Category=ModelCheck`:

```text
dotnet test --project tests/Puck.World.Protocol.Tests/Puck.World.Protocol.Tests.csproj -c Release --no-build --explicit on --filter-trait Category=ModelCheck
```

A change to the protocol (the model, its specification, or the engine code that
implements a transition) is made in the model first, and the model check is the
evidence a protocol invariant holds, so use it for a protocol change that
running the engine cannot demonstrate, or when the brief asks. Nothing makes it
a gate while the campaign suspends test requirements. Without `--explicit on`
the filter selects nothing.

The engine's half of that evidence is `CompanionCustodyRefinementLawTests`
(`tests/Puck.World.Server.Tests`, ordinary suite, under a minute): real
authorities run every single-fault schedule while the model follows, and every
peer call or crossing-log append the model does not enable is a failure. When a
change to an engine transition needs the model's evidence, run it beside the
model check (`--filter-class "*CompanionCustodyRefinementLawTests"`); a move it
reports as deferred is a protocol step the engine has not built.

## Leases and admission

The [lease reference](../../../../docs/reference/cli.md#puck-leaseshared-machine-work)
owns how leases queue, share slots and admit a start against the machine's
memory, disk, GPU and CPU headroom; this section is what an agent does with
them.

- Use the lead's CLI copy's `puck lease gpu --holder <leg> --wait 1200 -- <command...>`
  for one of the lead's GPU legs, and `puck lease heavy --holder <leg> --wait 7200 -- <command...>`
  for a heavy suite: a deep queue can take more than an hour. Run the request
  in the background and keep working. Both accept `--kind Step` for bounded
  focused checks, which selects a small expected peak. `--exclusive` waits for
  every other holder to finish and keeps the lease to itself, for a run that
  must not share the machine (a timing leg; the bench verbs request it
  themselves). `puck lease gpu --cold` says the command boots an empty mesh
  store, whose cold bake peaks far higher.
- A windowed World started with `puck_world_start` takes the same GPU lease
  itself (`holder`: the leg's name) and releases it when `puck_world_stop` ends
  the World or the World exits; `timeoutSeconds` bounds the whole admitted
  start, lease and admission waits included, and the pending stage names what
  it waits for (`waiting for memory headroom: ...`).
- Every World process the CLI starts goes through one launch, `WorldLaunch`,
  which admits the start before taking its lease. A lane never adds a memory
  check or a GPU lease around a verb that boots a World; a wait prints `gate:
  waiting for host capacity before <verb> ...` with a heartbeat, is bounded,
  and refuses the start when it does not return. A start that could never fit
  the machine is refused at once, by name. `puck host load` prints the same
  readings and each profile's expected peak, so read a refusal against it.
- A CPU-heavy test suite started by hand (`dotnet test`, a built test assembly)
  still needs `puck lease heavy`. A focused GPU law with a bounded small fixture
  and no World boot uses `puck lease gpu --kind Step` alone; do not reserve a
  heavy suite's peak for a small device check. Broader GPU suites that also do
  heavy CPU or memory work take both leases.
- Without `--wait` a held lease refuses at once, so a script that runs its next
  step regardless (a boot after a build) must check the lease's exit code, or
  it measures a stale binary. Read a leased command's exit code and its first
  lines, never only a filtered tail: a lease refusal (a missing `--holder`, an
  old protocol) prints once at the top and runs nothing, and a build piped
  through a filter looked finished while it had been refused.
- Sequence the lead's windowed starts and manually started GPU laws. Do not
  queue a heavy or GPU test behind your own pending windowed start: the test
  can reserve its heavy peak while waiting for the GPU, taking headroom the
  World needs. Finish the capture World before queuing the law, or finish the
  law before queuing the World.
- Keep each of the lead's GPU legs within its time box (at most 20 minutes for
  a GPU lease).
- A verb that builds the World (`puck test`, `canary`, `sweep`,
  `counters`, `docs citations`) and the MCP start wait for the `build` lease up
  to two hours (`CliLease.DefaultWait`) with the queue position on stderr, and
  the build then has its own thirty-minute limit, so a deep queue is not a
  reason to pass `--world-artifact` or to build privately; the flag is for
  booting a build made some other way.
- `gate` and `affected` hold the heavy lease through each heavy suite, and
  `puck test` holds it whenever it runs more than one world; a single world
  stays unleased. The verbs that bake or trace in their own process
  (`mesh audit`, `mesh preview`, `mesh scene`) hold it through their work,
  sized from their selection (one creation group is a `Step`, anything more a
  `OfflineBake`, judged by its own peak, never a measured test suite's), and take `--wait` like `puck lease heavy`, defaulting to two
  hours. The browser engine's publish (`official engine`) holds it as an
  `EnginePublish`, judged by its own process tree's measured peak. None of these is wrapped by hand. A child of a process that already
  holds a lease is admitted beside its parent's slot, so a run does not wait
  on itself.
- A GPU lease does not reserve CPU or memory. Parallel headless replay workers
  can starve startup and decoding while no other windowed World owns the GPU.
  Keep such a functional boot separate from a performance comparison: require
  readiness, settled bakes and completed timestamp windows, and record
  concurrent work when a quiet measurement is unavailable.
- The exclusive `.guard` handle proves lease ownership; holder metadata is
  diagnostic, and a Windows reader can leave an exited World's PID in it. Let
  the verb recover; never unlink the guard or infer ownership from the absence
  of a World alone.

Take the heavy lease once per suite run: one `puck test` invocation (or one
suite) per `puck lease heavy` acquisition, never a batch of runs under one hold,
so the queue rotates between lanes. Keep each hold to about 30 minutes; a run
that genuinely needs longer (`--reproduce` with its full recompute) holds it
alone and releases before the next. A script of several runs wraps each run in
its own `puck lease heavy` call.

Focused CPU-only laws with small fixtures can run directly; the heavy lease is
for memory-heavy or broad suite runs, not every invocation of a test assembly.
A whole class of rig laws is a suite run, however it is started: each law of
The render-pass laws build a residency and an irradiance volume on the
fake device, and the class run as one process (`--filter-class` on the test
assembly) holds many gigabytes with no lease to admit it. Name one law by
`--filter-method`, or run the class under `puck lease heavy`.

A timing measurement runs under
`puck lease quiet --holder <lane> --wait 600 --settle 30 -- <command...>`, which
queues a priority reservation, lets current holders finish, drains and holds
heavy, build and GPU, and runs the command once `puck host load`'s readings
show an idle machine for `--settle` seconds; `puck sweep` and Worlds nest inside
it, and `puck measure run` uses the same window for the lead's queued
questions ([quiet](../../../../docs/reference/cli.md#puck-lease-quieta-settle-window)).

A copy whose `CliLease.Protocol` is below the lease root's recorded protocol
refuses to queue, naming both protocols: merge the tip, rebuild and refresh the copy.
A lane that raises the protocol never runs its own copy's lease verbs against the
shared root before landing, since that stamps the root and stops every other lane's
copy: it checks against a private root instead, a scratch Git repository holding an
empty `Puck.slnx` (the file the CLI finds its checkout by), run from that directory.

In PowerShell, quote every forwarded colon-bearing switch after `--`
([toolchain caution](../../../../docs/development/contributing.md#hardware-and-toolchain-cautions)).
The lease starts its child without a shell, so on Windows a forwarded bare `bash`
resolves through `PATH` to WSL's `bash.exe`, which cannot see `D:/` paths, has no
.NET 11 and exits 127, and only after the queued lease was finally granted.
To hold one lease across several commands, forward Git Bash by its full path
(`"C:/Program Files/Git/usr/bin/bash.exe" <script>`) and run them from the script.

## Checking for a leak

A leak shows as memory that climbs across repetitions of one action, read after
a full collection; a long session is not needed and proves less, since its
working set mixes warm-up, caches and garbage. The owner's method, run by the
lead:

1. Boot one World (windowed for a GPU leak, under `puck lease gpu`, stopped
   within 10 minutes by its PID) and drive it from a stdin script, so every
   repetition is the same and no round trip spaces the cycles.
2. Warm up (`world.wait bakes <s>`, then some ticks), then `host.memory collect`
   as the baseline: a full blocking collection that compacts the large object
   heap, then process working set, private bytes and the managed heap by
   generation.
3. Repeat the cycle 10 to 20 times and run `host.memory collect` every few
   cycles.
4. Compare checkpoints. The managed heap after collection must stay flat. Read
   native growth as private bytes less the GC's committed bytes, so a native
   leak cannot hide behind a falling managed heap; a page-level probe
   (`VirtualQueryEx` over the process, split by private, write-combined and
   mapped pages) separates upload heaps from native heap.
5. A one-off rise over the first cycles that then holds is warm-up, not a leak.
   A rise every cycle is a leak: bisect the cycle by dropping actions from the
   script and repeating, then fix the action's cause. The managed heap read
   between collections shows each action's garbage, which bisects churn the
   same way.
6. Private bytes lag the GC: after a collection the GC reports its freed
   regions released, but the process holds them for a while, so a single
   private reading can sit several GB above the floor. Compare the floor
   across samples, never one reading.
7. Private bytes count the device's own heaps too. NVIDIA's Direct3D 12
   driver maps every device-local allocation into the process as
   write-combined private pages that are never in the working set, and
   charges them to the system commit one for one: a device-local byte costs a
   private byte and a commit byte but no RAM, so the device's peak is part of
   the private-byte peak `puck host load` admits a windowed World against.
   Host-visible buffers are write-combined too, but resident. `host.memory`'s
   walk prints these views as `driver-mapped` with their resident part and
   keeps them out of the host rows; read system memory as the working set.
   The same driver maps its shader disk cache (`NVIDIA/DXCache/*.nvph`)
   whole into every Direct3D 12 process and touches most of it at device
   creation, so a few hundred megabytes to a gigabyte of a windowed World's
   mapped working set is that file's clean pages. `host.memory` names the
   rest: `walk-mapped-by` sums the mapped views by what they hold (a file, or a
   paging-file section mapped for graphics, as code or otherwise) with their
   locked pages, `walk-mapped-largest` and `walk-mapped-files` name the views
   and the directories of their files, and `walk-backend-views` names, by
   family, the allocations holding a view a backend mapped
   (`HostMappedViews`), which the device-blocks rows already charge. The host
   row `mapped` is the resident mapped views no backend mapped.
8. Name the native and runtime rows before chasing them. The host rows are resident bytes. mimalloc's own committed
   figure (`allocator-stats-committed`) is a commit count, never what it holds: on Linux it commits each arena whole
   and keeps counting what it gave back, so it reads gigabytes above the resident row there. `host.memory`'s
   `allocator-arenas` reads the arenas by their pages (on Windows an arena whose pages are all free still reads as
   unnamed private memory in `private-largest`, a 1 GiB reservation without `,allocator`), `nt-heaps` names
   HeapAlloc's share of runtime-and-driver, and `host.memory names` sums the thousands of small owners (one per
   published mesh payload) that `owners` never lists. A thread's freed pages go back only on that thread: a worker
   returns its heap's free pages as it goes idle and everything its heap keeps once it has sat idle half a second
   (`MemoryAccount.WaitIdle`), and a `BoundedWorkQueue` runner returns them as it leaves.
9. Attribute managed holders by walking the heap, not by a sampled dump:
   `dotnet-gcdump report` samples a multi-GB heap and its per-type totals do
   not add up to it. A scratch ClrMD program (`Microsoft.Diagnostics.Runtime`
   4.x reads .NET 11; attach with `suspend: true`, since a snapshot of a large
   World fails) that sums live arrays by their referrer chain names the
   holders exactly. A suspended World shows the pause as one long frame in
   `host.frames`, so never attach during a frame-time reading.
