# Host Residency Parking & Sighting Correctness Review (`parking-review`)

Scope: `git diff 7bd470910c...HEAD` (`origin/lead/winter` at `7bd470910c` to `3631ffecb7` on `steam/host-sighted`, containing `steam/host-residency`).

---

## Findings

### Finding 1 — Non-seat host views (`composed.Camera` layouts, operator camera, 0-seat overview fallback, and camera exports) report `SeatsHere == 0` and park the live host on screen once cadence stands

- **Severity:** `defect`
- **Invariant broken:** Invariant 1 (*Nothing observed is ever parked*) and Invariant 4 (*Settled is never declared while a needed residency is owed*)
- **Where:**
  - `src/Puck.World.Client/WorldFramePresenter.cs:2032-2110`, `2288-2298`, `2340-2369`
  - `src/Puck.World.Presentation/WorldRenderRoot.cs:151-158`
  - `src/Puck.SdfVm/SdfWorldPasses.cs:73`, `549-552`, `652-670`, `715`, `893`
  - `src/Puck.SdfVm/SdfWorldResidency.cs:302`, `997-1014`
  - `src/Puck.World.Presentation/WorldScreenBinder.Device.Bakes.cs:29`, `39`, `112`, `144`
  - `src/Puck.World.Presentation/WorldMeasurementState.cs:45`
- **Evidence:**
  In `src/Puck.World.Client/WorldFramePresenter.cs:2032-2110` and `2288-2298`, operator-camera and named-camera slots (`composed.Camera`, used by inspection layouts such as `view.override layout three-quarter`, `view.override camera ...`, and authored camera layouts) `continue` before `seatSlotBound[slot] = true`, and the 0-seat overview fallback (`lines 2340-2369`) runs after `m_seatsHere` is written:
  ```csharp
        var seatsHere = 0;

        for (var slot = 0; (slot < m_seatRoutes.Length); slot++) {
            if (!seatSlotBound[slot]) {
                m_seatRoutes[slot] = default;
            } else if (m_seatRoutes[slot].Scene is null) {
                seatsHere++;
            }
        }

        Volatile.Write(location: ref m_seatsHere, value: seatsHere);
  ```
  Meanwhile `m_host` is permanently marked `Sighted = true` at construction (`src/Puck.SdfVm/SdfWorldPasses.cs:73`), so `PrepareRead` (`line 715`) never calls `Observe` on it, and `PrepareRender` (`line 893`) only calls `Want(consumer: instance, why: "rendered")` on frames where `"world"` actually renders — **not** on frames where the cadence gate (`SdfWorldPasses.IsUnchanged`) holds `"world"` standing:
  ```csharp
        if (!residency.Sighted) { residency.Observe(reader: instance); }
  ```
- **Concrete failure scenario:**
  1. **State:** Boot a lab or `gallery-root` with a local seat (or 0 seats in spectator overview) and switch to a camera-framed layout (`view.override layout three-quarter`, `view.override camera`, or operator camera).
  2. **Frame 1:** `Dress` takes the `composed.Camera` branch (`WorldFramePresenter.cs:2033` or `2072`) and `continue`s; `m_seatsHere` is written as `0` (`line 2298`). `"world"` renders view 0 of `m_host`; `PrepareRender("world")` (`SdfWorldPasses.cs:888, 893`) stamps `m_observedAt` and `m_wantedAt`.
  3. **Frames 2–15 (~0.25 s):** Camera and scene are still. Initial coarse meshes land (`MeshPathBake.DrawsPending == false`) and temporal history converges while `MeshPathBake` still owes finer detail tiers (`!DetailSettled`) and `MeshIrradiance` is still converging (`MeshIrradiance.Settling == true`). `SdfWorldResidency.IsUnchanged` (`SdfWorldResidency.cs:997-1014`) ignores `DetailSettled` and `MeshIrradiance.Settling`, so `"world"` stands unchanged and `PrepareRender("world")` stops running. Neither `m_hostSeated()` (`SeatsHere == 0`) nor `PrepareRead("world")` (`m_host.Sighted == true`) refreshes `m_wantedAt` or `m_observedAt`.
  4. **Frame ~135 (`2.0 s` = `PressedParkSeconds`):** `m_host.SightLetGo` flips to `true` and `m_host.UnobservedSeconds()` reaches `2.0 s`. `ParkUnobserved()` (`SdfWorldPasses.cs:652-670`) **parks `m_host` while `"world"` is displayed on the root**, retiring `m_tables` and stopping tier refinement and probe lighting mid-convergence (and even overriding `MeshesFirstArriving` at `line 656` if coarse meshes stalled without `DrawsPending`).
  5. **Result:** `binder.HostStandsAside` (`ViewHost is { StandsParked: true } && Presenter is { SeatsHere: 0 }`, `WorldScreenBinder.Device.Bakes.cs:29`) immediately becomes `true`. `world.wait bakes` (`IsSettledSince`) and `WorldMeasurementState.PartialReason()` declare the world **settled** (`null`) while the on-screen boot world is unrefined and unlit (and after `ForgetLightingSeconds` = 60 s, `Upkeep` disposes `MeshIrradiance` as well). The same happens when all seats are routed elsewhere while a boot-world camera view (`m_cameraViews`) is displayed on a HUD or probe export and stands unchanged for 2 s.
- **Suggested fix:**
  Track whether any displayed root view or active camera export resolves to the boot world (not merely whether a `seatSlotBound` seat is unrouted). Have `WorldViewGraphHost` / `WorldFramePresenter` want the residency of every displayed root view (`world`, `world$2`..`world$M` when unrouted, including operator, named, and 0-seat overview cameras) and every displayed boot camera view each frame before `ParkUnobserved`, independent of `IsUnchanged`, and gate `HostStandsAside` on no root/camera view displaying `ViewHost` rather than `SeatsHere == 0`.

---

### Finding 2 — `SdfWorldResidency.Park()` forgets to reset `m_tablesBuilt`, causing `SdfWorldPasses.BuildAsync` to dereference `null` `Tables` (plus an async continuation race)

- **Severity:** `defect`
- **Invariant broken:** Invariant 3 (*A wake is complete before use; no frame reads a parked residency's freed resources*) and Invariant 5 (*Thread ordering*)
- **Where:**
  - `src/Puck.SdfVm/SdfWorldResidency.Parking.cs:168-178`
  - `src/Puck.SdfVm/SdfWorldResidency.cs:69-70`, `523-524`, `562-563`, `1591`
  - `src/Puck.SdfVm/SdfWorldPasses.cs:189-195`
  - `src/Puck.SdfVm/SdfSkyEnvironmentPasses.cs:112-113`
- **Evidence:**
  `ReleaseDeviceObjects` (`src/Puck.SdfVm/SdfWorldResidency.cs:523-524`) resets both `m_ready` and `m_tablesBuilt`:
  ```csharp
        ResetReady();
        Reset(source: ref m_tablesBuilt);
  ```
  `Park()` (`src/Puck.SdfVm/SdfWorldResidency.Parking.cs:168-178`) clears `m_tables = null` and calls `ResetReady()`, but **never calls `Reset(source: ref m_tablesBuilt)`**:
  ```csharp
        m_tables = null;
        m_probeTables = null;
        m_parked = true;
        m_wakeOwed = false;
        m_wokenAt = 0L;
        m_parkedAt = (m_clock?.GetTimestamp() ?? 0L);
        m_lightingForgotten = false;
        m_parks++;
        ForgetContent();
        ResetReady();
  ```
  Meanwhile `SdfWorldPasses.BuildAsync` (`src/Puck.SdfVm/SdfWorldPasses.cs:189-195`) runs on the thread pool and assumes `view.Residency.Tables` is non-null once `WaitTablesAsync` completes:
  ```csharp
            if (OnDemandKernelsOf(context: context) is { Length: > 0 } kernels) {
                await view.Residency.WaitTablesAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                Volatile.Write(location: ref m_onDemandSource, value: new OnDemandSource(Cache: context.Pipelines, Device: context.Device));
                await Task.WhenAll(
                    view.Residency.Tables!.Pipelines.BuildOnDemandAsync(cache: context.Pipelines, device: context.Device, kernels: kernels, cancellationToken: cancellationToken),
                    view.Residency.WaitReadyAsync(cancellationToken: cancellationToken)
                ).ConfigureAwait(continueOnCapturedContext: false);
            }
  ```
- **Concrete failure scenario:**
  1. **State:** `m_host` builds `m_tables` at boot (`EnsureTables` completes `m_tablesBuilt` at `SdfWorldResidency.cs:1591`). Seats route elsewhere; after 2 s, `Park()` sets `m_tables = null` and resets `m_ready`, leaving `m_tablesBuilt.Task` completed.
  2. **Frame order:** While `m_host` is parked — e.g., the window resizes or render ceiling changes on a node bound to `m_host` (a boot camera view or `"world"` on the frame a seat returns before `Tables` is rebuilt; see Finding 3) — `ShaderPipelineRenderNode.EnsureBuild` starts a candidate build on the thread pool, invoking `SdfWorldPasses.BuildAsync` for `Resolve`, `ViewsReflections`, `ViewsFilter`, `ViewsBins`, `FieldView`, or binned `Views`.
  3. **Result:** `await view.Residency.WaitTablesAsync(cancellationToken)` (`line 190`) returns synchronously because `m_tablesBuilt.Task` is still completed from before the park, and `view.Residency.Tables!.Pipelines.BuildOnDemandAsync(...)` (`line 193`) throws `NullReferenceException` on the thread pool, faulting the node's candidate build. Even with `Reset(ref m_tablesBuilt)` added, `RunContinuationsAsynchronously` allows the frame thread to call `Park()` (`m_tables = null`) between `TrySetResult()` and the thread-pool continuation reading `view.Residency.Tables!` (`SdfWorldPasses.cs:193` and `SdfSkyEnvironmentPasses.cs:113`).
- **Suggested fix:**
  Add `Reset(source: ref m_tablesBuilt);` to `SdfWorldResidency.Park()` (`SdfWorldResidency.Parking.cs:177`), and in both `SdfWorldPasses.BuildAsync` (`SdfWorldPasses.cs:189-195`) and `SdfSkyEnvironmentPasses.BuildAsync` (`SdfSkyEnvironmentPasses.cs:112-113`), loop on `while (residency.Tables is not { } tables) { await residency.WaitTablesAsync(...); }` (and similarly capture `tables = residency.Tables` after `WaitReadyAsync`, retrying if a concurrent `Park()` cleared it).

---

### Finding 3 — `BeginFrame` reads `SeatsHere` from frame `F-1` before `Dress` writes frame `F`, leaving a returning seat's host parked through `Refresh` and breaking `CanFollow`

- **Severity:** `defect`
- **Invariant broken:** Invariant 3 (*When a seat returns to a parked host, its tables, bake state and lighting are rebuilt or owed before any frame reads them*) and Invariant 5 (*Thread and frame ordering*)
- **Where:**
  - `src/Puck.SdfVm/SdfWorldPasses.cs:547-564`, `603-605`, `706-718`, `1032-1048`, `1112-1140`
  - `src/Puck.World.Client/WorldFramePresenter.cs:2288-2298`
  - `src/Puck.World.Presentation/WorldRenderRoot.cs:151-158`
- **Evidence:**
  In `src/Puck.SdfVm/SdfWorldPasses.cs:547-564`, `m_hostSeated()` (`frameSource.SeatsHere > 0`) and `ParkUnobserved()` execute **before** `CaptureForPack(residency: host)` invokes `WorldFramePresenter.Dress` (which is what computes and writes `m_seatsHere` at `WorldFramePresenter.cs:2298`):
  ```csharp
        // A seat presented in the host's world wants it before parking is decided, and a parked host it wants builds its
        // tables below in this same frame.
        if ((m_host is { IsReleased: false } seated) && (m_hostSeated?.Invoke() ?? false)) {
            seated.Want(consumer: "seats", why: "seated");
        }
        ParkUnobserved();
        // A frame that ended before its readers were all prepared leaves captures of its own behind.
        m_packsPending.Clear();
        m_capturesPending.Clear();
        m_captureReaders.Clear();
        if (m_host is { IsReleased: false } host) {
            CaptureForPack(residency: host, context: in context);
        }
        // A parked residency the sight wanted, or a render asked for, builds its tables this frame whether or not anything
        // reads it, so its world and lighting stand before its glass is seen.
        foreach (var residency in m_residencies.Keys) {
            if (residency is { IsParked: true, StandsParked: false }) { CaptureForPack(residency: residency, context: in context); }
        }
  ```
  And in `Refresh` (`src/Puck.SdfVm/SdfWorldPasses.cs:1112-1140`):
  ```csharp
            if (
                (entry.Followed is { } followed) &&
                !ReferenceEquals(
                    objA: followed.Residency,
                    objB: current.Residency
                )
            ) {
                _ = current.Residency.Prepare(context: in m_context);
            }
        }
        if ((entry.Followed is { } departed) && (view is { } arrived)) {
            RequestOnDemand(from: departed, to: arrived);
        }
        if ((view is not null) && (entry.Followed != view)) {
            if (
                (entry.Followed is not { } from) ||
                (view is not { } to) ||
                !CanFollow(
                    from: from,
                    to: to
                )
            ) {
                entry.Switches++;
            }

            entry.Followed = view;
        }
  ```
- **Concrete failure scenario:**
  1. **State:** Seat 0 was routed to world `R` (`m_seatsHere == 0` from frame `F-1`), `"world"` follows `RoutedResidency`, and `m_host` stands parked (`m_parked = true`, `m_wakeOwed = false`, `StandsParked = true`, `m_tables = null`). Before frame `F`, seat 0 crosses back into the boot world (`m_continuum.PresentedElsewhere(slot: 0)` is now `null`).
  2. **Frame `F`, `BeginFrame`:**
     - `line 549`: `m_hostSeated()` reads `SeatsHere` from frame `F-1` (`0` -> `false`), so `m_host.Want("seats", "seated")` is **not** called.
     - `line 558`: `CaptureForPack(host)` runs `Dress`, which updates `m_seatsHere = 1` and unroutes view 0 back to `m_host`.
     - `line 563` & `line 603`: `m_host.StandsParked` is still `true`, so `BeginPack` -> `EnsureTables` returns `false` (`SdfWorldResidency.cs:1542`) and `m_host.Tables` remains `null`.
  3. **Frame `F`, `PrepareReaders` -> `PrepareRead("world")` (`line 706`):**
     - `Refresh("world")` resolves `"world"` to `SdfWorldView(m_host, 0)`.
     - `line 1119`: calls `m_host.Prepare(in m_context)` so `m_host.Tables` exists for `CanFollow` — **no-op because `m_host.StandsParked` is still `true`**!
     - `line 1123`: `RequestOnDemand` skips because `to.Residency.Tables` is `null`.
     - `line 1131`: `CanFollow(from: RoutedResidency, to: m_host)` returns `false` (`to.Residency.Tables` is `null` at `line 1043`), incrementing `entry.Switches++` (`CountsChanged = true`).
  4. **Result:** Instead of rebuilding `m_host.Tables` synchronously from its kept `m_pipelines` lease and `"world"` following `m_host` in place with zero held frames, node `"world"` is forced into an asynchronous render-graph rebuild (`EnsureBuild` -> `BuildAsync`, which also triggers Finding 2 if `BuildAsync` runs before `PrepareRender` wakes `m_host`), holding the departed world's image across frames. Conversely, on frame 0 `SeatsHere` is `0` even with a local seat at home, on departure `SeatsHere` stays `> 0` for one stale frame, and for a portal window onto home (`WantSightedWorlds` inside `CaptureForPack(host)` at `line 558`), `ParkUnobserved` at `line 552` can retire `m_host.Tables` on the exact frame `WantSightedWorlds` at `line 558` wakes it and `BeginPack` at `line 603` allocates brand-new tables.
- **Suggested fix:**
  Resolve current-frame seat routing / home-view presence in `WorldFramePresenter.PrepareGraph` (which runs in `RenderGraphRuntimeNode.Prepare` **before** `SdfWorldPasses.BeginFrame`), rather than reading `m_seatsHere` written later in the frame by `Dress`.

---

### Finding 4 — `SdfWorldPasses.BeginFrame` skips `m_host` in `m_minimumServed`, starving a `Want`-woken unrendered host of uploads (`BindsBackgroundWork == false`)

- **Severity:** `defect`
- **Invariant broken:** Invariant 3 (*A wake is complete before use*)
- **Where:**
  - `src/Puck.SdfVm/SdfWorldPasses.cs:576-598`, `764-779`
  - `src/Puck.SdfVm/SdfWorldTables.Bindings.cs:70`
  - `src/Puck.SdfVm/SdfWorldResidency.Parking.cs:92-96`, `144-152`
- **Evidence:**
  `Want` (`src/Puck.SdfVm/SdfWorldResidency.Parking.cs:93-96`) promises:
  ```csharp
    /// parked one builds its tables at its next preparation, which <see cref="SdfWorldPasses.BeginFrame"/> serves
    /// whether or not anything reads it, so its world and lighting stand before its glass is seen.
  ```
  Yet `BeginFrame` (`src/Puck.SdfVm/SdfWorldPasses.cs:576-578`) unconditionally excludes `m_host` from `m_minimumServed`:
  ```csharp
        m_minimumServed.Clear();
        foreach (var residency in m_residencies.Keys) {
            if (residency.IsReleased || ReferenceEquals(objA: residency, objB: m_host) || !residency.OwesPreparation) { continue; }
  ```
  And as `StageMinimum`'s own invariant comment (`lines 766-769`) notes, packing alone without `Stage` leaves `SdfWorldTables.BindsBackgroundWork` (`src/Puck.SdfVm/SdfWorldTables.Bindings.cs:70`) `false`:
  ```csharp
    internal bool BindsBackgroundWork => ((m_uploads > 0UL) && (m_bindingRevision == m_uploadedBindingRevision) && (m_backgroundProgram is not null));
  ```
- **Concrete failure scenario:**
  1. **State:** All seats are routed to world `R`, and `m_host` has parked after its initial coarse meshes already baked (`MeshesFirstArriving == false`, so `ArrivingWorld` will not schedule an unseen arrival render).
  2. **Frame order:** A player in world `R` walks toward a return portal onto the boot world (`feed.Home` -> `ViewHost` = `m_host`, `WorldScreenBinder.Nesting.cs:520-521`) while the portal glass is still out of sight (`PortalSight.Unseen`, within walk-lead distance). `WantSightedWorlds` calls `m_host.Want(consumer, "walk", metres)`.
  3. On the next frame, `m_host` builds fresh `SdfWorldTables` (`m_uploads == 0`, `m_uploadedBindingRevision == -1`, `m_wokenAt = now`) and packs its frame in `ReadsPrepared` / `PackAhead`. Because the portal glass is still `Unseen`, no view renders `m_host`. Because `line 577` skipped `m_host`, `StageMinimum` (`line 774`) never calls `m_host.Stage(context)` (and `StageOwedCopies` at `line 796` does nothing unless `OwesUploadCopies` happens to be true, and even then a subsequent frame's pack advances `m_bindingRevision` past `m_uploadedBindingRevision`).
  4. **Result:** `m_host.Tables.BindsBackgroundWork` stays `false`. Every frame's `Upkeep()` (`SdfGpuWork.cs:699, 870`) increments `m_unbound` and runs **zero** bake dispatches, mesh landings, or probe lighting traces while `Waking`'s `1.5 s` `WakeHoldSeconds` timer (`SdfWorldResidency.Parking.cs:147`) runs down to zero. When the player rounds the corner >= 1.5 s later, `Waking` has already expired and the portal draws `m_host` before its lighting republished or its meshes landed.
- **Suggested fix:**
  In `SdfWorldPasses.BeginFrame` (`lines 576-598`), `m_host` was already captured at `line 558`, so it needs no second capture, but whenever `m_host is { IsReleased: false, OwesPreparation: true }` add `m_host` to `m_minimumServed` so `StageMinimum` submits its upload when no view renders it (`Stage` is a no-op if a view also renders `m_host` later in the same frame).

---

### Finding 5 — `PublishFarProduct` treats a parked, half-baked `ViewHost` as settled because `MeshesArriving` checks `!m_parked`, caching a truncated far product or stalling sky rendering forever

- **Severity:** `defect`
- **Invariant broken:** Invariant 1 (*Nothing needed is parked before completion*) and Invariant 3 (*No consumer reads a parked residency's incomplete state*)
- **Where:**
  - `src/Puck.World.Presentation/WorldScreenBinder.Device.Far.cs:63-65`, `72-74`, `116-131`
  - `src/Puck.SdfVm/SdfWorldResidency.cs:285`
  - `src/Puck.World.Presentation/WorldScreenBinder.Device.Infinity.cs:157-160`, `173`
- **Evidence:**
  `PublishFarProducts` (`src/Puck.World.Presentation/WorldScreenBinder.Device.Far.cs:72-74` and `116-120`) polls `ViewHost` every reconcile and relies on `residency.MeshesArriving` to reject an unfinished bake:
  ```csharp
        // One build a version: a version whose build failed or kept nothing is not built again until the world changes.
        if ((state.BuiltFor == mirror.Document.Version) || (Stopwatch.GetTimestamp() < state.RetryAt)) { return; }
        // The product is taken from a settled residency only: one still bringing its meshes would leave out what it owes.
        if (residency.MeshesArriving || (residency.Frame is not { } frame)) { return; }
  ```
  `SdfWorldResidency.MeshesArriving` (`src/Puck.SdfVm/SdfWorldResidency.cs:285`) returns `false` the instant `m_parked` becomes `true`, **even when `MeshPathBake.Pending` is still `true`**:
  ```csharp
    public bool MeshesArriving => (!m_parked && (MeshPathBake.Pending || (m_tables?.MeshesArriving ?? false)));
  ```
- **Concrete failure scenario:**
  1. **State:** The boot world offers `render.farProduct`, or a seat joins routed on a moon whose sky draws `"boot"` with `farProduct: true` (`NoteFarWanted("boot")` -> `BootOffersFarProduct` is `true`, `SeatsHere == 0`).
  2. **Frame order & Result (Subcase A — partial bake before park):** During the initial `2.0 s` before `ViewHost` parks, 2 fast static groups finish baking into `ViewHost.Frame.DrawRows` while 15 heavier static groups remain pending (`MeshPathBake.Pending == true`). At `2.0 s`, `ParkUnobserved()` parks `ViewHost` (`m_parked = true`). On the very next frame's `PublishFarProducts()`, `host.MeshesArriving` flips to `false` solely because `!m_parked` is `false`. `PublishFarProduct` takes the 2 partial draws from `host.Frame`, derives a mutilated far-product missing 15 static groups, stores it in `SdfMeshLibrary`, and permanently latches `state.BuiltFor = mirror.Document.Version` (`line 111`), rendering a broken planet in the moon's sky for the rest of the session.
  3. **Frame order & Result (Subcase B — zero static draws before park):** `ViewHost` parks before any static draw lands (`inputs` is `null` at `line 124`). Nothing calls `ViewHost.Want(...)` for `BootOffersFarProduct`, so `ViewHost` stays parked forever, `FarProductOf("boot")` stays `null`, and `FarSourceResident("boot")` (`line 63`) keeps `waits == true` (`WorldScreenBinder.Device.Infinity.cs:160, 173`), leaving the boot world permanently absent from the sky.
- **Suggested fix:**
  In `PublishFarProduct` (`WorldScreenBinder.Device.Far.cs:119`), guard `if (residency.IsParked || residency.MeshPathBake.Pending || residency.MeshesArriving || (residency.Frame is not { } frame)) { return; }`. In `PublishFarProducts` (`lines 72-74`), while `BootOffersFarProduct(boot.Mirror)` holds and `state.BuiltFor != boot.Mirror.Document.Version` (and `Stopwatch.GetTimestamp() >= state.RetryAt`), call `host.Want(consumer: "far-product", why: "far-product")` (with Finding 4 fixed so `StageMinimum` stages `m_host`) until the far product builds once, after which `host` lets go and parks.

---

### Finding 6 — `PrepareRender` calls `m_host.Want(instance, "rendered")` even when `instance` is an unseen behind-glass home portal (`feed.Home`), preventing arrival renders from letting go

- **Severity:** `defect`
- **Invariant broken:** Invariant 2 (*Nothing unobserved stays resident*) and the single sighting/parking rule
- **Where:**
  - `src/Puck.SdfVm/SdfWorldPasses.cs:886-894`
  - `src/Puck.World.Presentation/WorldScreenBinder.Nesting.cs:498-508`, `519-525`
  - `src/Puck.SdfVm/SdfWorldResidency.Parking.cs:83-87`
- **Evidence:**
  `SdfWorldResidency.SightLetGo` (`src/Puck.SdfVm/SdfWorldResidency.Parking.cs:83-87`) exists specifically so an unseen portal window rendered only for mesh arrival (`ReserveArrivals` / `ArrivingWorld`) does **not** keep its world awake:
  ```csharp
    /// <summary>Gets whether the presentation's sight judges the residency and has not wanted it for
    /// <see cref="PressedParkSeconds"/>: no rendering view sees its glass or is led to it. A window kept rendering only so
    /// the world's meshes arrive is not kept for such a world, whose render would otherwise observe it every frame and
    /// keep it from ever parking.</summary>
    public bool SightLetGo => (m_sighted && (m_clock is { } clock) && (clock.GetElapsedTime(startingTimestamp: m_wantedAt).TotalSeconds >= PressedParkSeconds));
  ```
  For every non-host behind-glass residency, `PrepareRender` calls `Observe` only, **never** `Want`. For `m_host`, `PrepareRender` (`src/Puck.SdfVm/SdfWorldPasses.cs:893`) unconditionally calls `Want` for **every** instance that resolves to `m_host` — including a behind-glass session view (`session$...` with `feed.Home == true`, which `ResidencyOfFeed` maps to `ViewHost` at `WorldScreenBinder.Nesting.cs:520-521`):
  ```csharp
        if (ReferenceEquals(objA: residency, objB: m_host)) { residency.Want(consumer: instance, why: "rendered"); }
  ```
- **Concrete failure scenario:**
  1. **State:** All local seats are routed in world `R` (`SeatsHere == 0`), which contains an out-of-sight return portal (`session$0`, `feed.Home == true`) pointing back to a heavy boot world whose `ViewHost.MeshesFirstArriving` is `true`.
  2. **Frame order:** `WorldScreenBinder.ArrivingWorld("session$0", ...)` (`WorldScreenBinder.Nesting.cs:498-508`) returns `ViewHost` because `SightLetGo` is initially `false`. `WorldViewGraphHost.ReserveArrivals` schedules `"session$0"` to render offscreen so its meshes arrive.
  3. Every frame `"session$0"` renders, `SdfWorldPasses.PrepareRender("session$0")` resolves `residency == m_host` and executes `m_host.Want("session$0", "rendered")`, stamping `m_wantedAt = now`.
  4. **Result:** `m_host.SightLetGo` **never** becomes `true` while `MeshesFirstArriving` holds, defeating `SightLetGo` and keeping `ViewHost` fully resident and baking all coarse groups even though no seat is in the boot world and no camera sees or nears the portal glass.
- **Suggested fix:**
  Remove `if (ReferenceEquals(objA: residency, objB: m_host)) { residency.Want(consumer: instance, why: "rendered"); }` from `SdfWorldPasses.PrepareRender`, and have the presentation layer (`WorldViewGraphHost`) call `Want` for displayed root/camera views while behind-glass `session$...` views want their residency solely through `WantSightedWorlds` — the exact same rule every other residency follows.

---

### Finding 7 — `WorldRenderProbe.ConditionsHold` omits `SeatsHere == 0`, and `WorldRenderProbe.NotReadyReason` reports `"residency 'world' is parked..."` when ready and masks real wait reasons when unready

- **Severity:** `likely defect`
- **Invariant broken:** Invariant 4 (*Settled is never declared while a needed residency is owed*)
- **Where:**
  - `src/Puck.World.Presentation/WorldRenderProbe.cs:106-111`, `118-121`
  - `src/Puck.SdfVm/SdfWorldResidency.cs:384-394`
  - `src/Puck.World.Presentation/WorldScreenBinder.Device.Bakes.cs:29`, `51-56`
  - `src/Puck.World.Presentation/WorldMeasurementState.cs:28-30`
- **Evidence:**
  In `src/Puck.World.Presentation/WorldRenderProbe.cs:106-121`:
  ```csharp
    public string? NotReadyReason => (((Residency is { } residency) && (Root is { } root))
        ? (residency.NotReadyReason ?? (root.Runtime.Render.Reason ?? (root.Runtime.UnservedCaptureReason ?? (root.Runtime.InFlightReason ?? (IsReady
            ? null
            : "the root has produced no frame since every readiness condition held")))))
        : "the renderer has not been composed: no frame has been produced"
    );
    ...
    private bool ConditionsHold => (
        (Residency is { IsReady: true } or { StandsParked: true }) &&
        (Root?.Runtime is { Render.IsRendered: true, UnservedCaptureReason: null, FirstFramesCompleted: true })
    );
  ```
  While `Residency.StandsParked` is `true`, `Residency.IsReady` is `false` and `Residency.NotReadyReason` (`src/Puck.SdfVm/SdfWorldResidency.cs:392-393`) returns non-null:
  ```csharp
                : (((m_tables is null) && StandsParked)
                    ? $"residency '{Name}' is parked: it gave its tables back and builds them again when a render or the sight wants it"
                    : m_pipelines.Describe()))));
  ```
- **Concrete failure scenario:**
  1. **State:** Client is routed in world `R`, and `ViewHost` has parked (`StandsParked == true`).
  2. **Scenario A (`NotReadyReason` corruption and masking):**
     - Any caller reading `probe.NotReadyReason` directly while `probe.IsReady == true` gets `"residency 'world' is parked..."` instead of `null`.
     - Whenever `probe.IsReady` becomes `false` while `ViewHost` stands parked (e.g., an armed screenshot/capture sets `UnservedCaptureReason`, or a newly routed view sets `FirstFramesCompleted == false` / `InFlightReason`), `probe.NotReadyReason` short-circuits on `residency.NotReadyReason ?? ...` at `line 107`, hiding the real capture/in-flight reason behind `"residency 'world' is parked..."` in both `WorldMeasurementState.PartialReason()` (`WorldMeasurementState.cs:29`) and `WorldScreenBinder.PendingReasonSince()` (`WorldScreenBinder.Device.Bakes.cs:52`).
  3. **Scenario B (missing `HostStandsAside` guard in `ConditionsHold`):** Unlike `WorldScreenBinder.HostStandsAside` (`ViewHost is { StandsParked: true } && Presenter is { SeatsHere: 0 }`), `ConditionsHold` accepts `Residency is { StandsParked: true }` even on the frame `Dress` has already brought a seat home (`SeatsHere > 0`) while `StandsParked` is still `true` (Finding 3); if `m_readiness` has not latched yet, `ConditionsHold` evaluates `true` while the needed host residency still has `Tables == null`.
- **Suggested fix:**
  Share `HostStandsAside` (updated per Finding 1) with `WorldRenderProbe`: check `(Residency is { IsReady: true } || HostStandsAside)` in `ConditionsHold`, and use `(HostStandsAside ? null : residency.NotReadyReason)` in `WorldRenderProbe.NotReadyReason`.

---

### Finding 8 — `SightLetGo` passes sentinel `m_wantedAt == 0L` to `TimeProvider.GetElapsedTime`, coupling `JudgeBySight()` to the clock's raw timestamp origin and dropping pre-table `Want` calls

- **Severity:** `likely defect`
- **Invariant broken:** Invariant 2 (*After the wait, an unobserved residency parks whatever the order in which seats arrived, rendered and left, including a host never rendered at all*)
- **Where:**
  - `src/Puck.SdfVm/SdfWorldResidency.Parking.cs:73`, `87`, `106`, `112`, `131-135`
  - `src/Puck.SdfVm/SdfWorldResidency.cs:1578-1579`
- **Evidence:**
  `SecondsSince` (`src/Puck.SdfVm/SdfWorldResidency.Parking.cs:135`) treats `0L` as the "never taken" sentinel, and `Want` (`line 106`) leaves `m_wantedAt == 0L` whenever called before `EnsureTables` sets `m_clock`:
  ```csharp
    public bool SightLetGo => (m_sighted && (m_clock is { } clock) && (clock.GetElapsedTime(startingTimestamp: m_wantedAt).TotalSeconds >= PressedParkSeconds));
    ...
    public void Want(string consumer, string why, float metres = float.NaN) {
        m_sighted = true;
        m_wantedBy = consumer;
        m_wantedWhy = why;
        m_wantedMetres = metres;
        if (m_clock is { } clock) { m_wantedAt = clock.GetTimestamp(); }
        ClaimWake();
    }
    internal void JudgeBySight() => m_sighted = true;
    ...
    private double SecondsSince(long at) => ((m_clock is { } clock) && (at != 0L)) ? clock.GetElapsedTime(startingTimestamp: at).TotalSeconds : -1d;
  ```
- **Concrete failure scenario:**
  1. **Epoch dependence when `m_wantedAt == 0L`:** `JudgeBySight()` sets `m_sighted = true` with `m_wantedAt = 0L` (a sentinel never returned by `clock.GetTimestamp()`). Once `EnsureTables` sets `m_clock`:
     - On `TimeProvider.System` (`Stopwatch.GetTimestamp()`), if the OS uptime exceeds 2 s, `GetElapsedTime(0L)` is immediately hours (`>= PressedParkSeconds`), so `SightLetGo` turns `true` 0.0 s after table creation rather than after `PressedParkSeconds`; on `VirtualClock.ForDevice()` (which starts at `+1.0 s`), it turns `true` after `1.0 s`; and on any `TimeProvider` whose `GetTimestamp()` is negative (e.g., signed hardware counter wrap or custom provider), `(now - 0L)` is negative and **`SightLetGo` stays `false` forever**, keeping an arriving host from ever letting go of `MeshesFirstArriving` (`SdfWorldPasses.cs:656`).
  2. **Pre-table `Want` dropped:** While `m_pipelines` compiles on initial frames (`m_clock is null`), `Want("seats", "seated")` leaves `m_wantedAt = 0L`. If the seat routes away on the frame `EnsureTables` completes, `m_wantedAt` is still `0L` and `SightLetGo` immediately evaluates `GetElapsedTime(0L)` instead of waiting `PressedParkSeconds` from that `Want`.
- **Suggested fix:**
  Record `m_wantedBeforeClock = true` in `Want` when `m_clock is null`, and initialize `m_wantedAt = m_clock.GetTimestamp()` in `EnsureTables` when `m_wantedBeforeClock` is set. In `SightLetGo`, never pass sentinel `0L` to `GetElapsedTime`: when `m_wantedAt == 0L`, evaluate `(UnobservedSeconds() >= PressedParkSeconds)` (which measures from `m_observedAt` stamped at `EnsureTables`), or treat `m_wantedAt == 0L` explicitly as never-wanted without calling `GetElapsedTime(0L)`.

---

### Finding 9 — Parked `m_host` still copies its full `SdfFrame` and runs `SdfMeshDresser` + `SdfMeshPathBake.PrepareFrame` every frame, and `BeginFrame` walks historical `m_entries`

- **Severity:** `question`
- **Invariant broken:** Invariant 6 (*Scale*)
- **Where:**
  - `src/Puck.SdfVm/SdfWorldPasses.cs:37`, `525-530`, `557-559`
  - `src/Puck.SdfVm/SdfWorldResidency.cs:1486-1520`
  - `src/Puck.SdfVm/SdfMeshDresser.cs:84-95`
  - `src/Puck.SdfVm/SdfMeshPathBake.cs:898-960`
  - `src/Puck.World.Client/WorldViewNames.cs:72`, `87`, `100`, `115-122`
- **Evidence:**
  1. Even while `m_host.StandsParked` is `true`, `SdfWorldPasses.BeginFrame` (`line 558`) calls `CaptureForPack(host)` -> `host.Capture(context)` (`SdfWorldResidency.cs:1486-1520`), which not only runs `WorldFramePresenter.Dress` to place cameras for routed scenes, but also copies the boot world's `SdfFrame` (`line 1500`) and runs `PublishCaptured` (`lines 1514-1515`):
     ```csharp
        MeshDemand.Observe(frame: frame, height: m_height);
        try { frame = m_meshDresser.Dress(frame: frame); } catch (SdfDressFaultException) {
     ```
     `m_meshDresser.Dress` calls `m_bake.PrepareFrame(frame)` (`SdfMeshPathBake.cs:898-960`), joining and posting a worker-lane demand measurement (`JoinMeasure` / `PostMeasure`), indexing copies, revisiting operand readers, retiering, and retaining all dressed mesh claims in `m_meshDresser` / `MeshPathBake` host memory every frame — `O(G_boot + C_boot)` per frame for a boot world nothing renders.
  2. Separately (pre-existing in `SdfWorldPasses.cs:37, 525-530`), `m_entries` retains every `Entry` for the lifetime of `SdfWorldPasses`, including per-authority nested names `routed$<digest>$<screen>`, `routed$<digest>$camera$<camera>`, and `routed$<digest>$sky$<layer>` (`WorldViewNames.cs:72, 87, 100, 115`). `BeginFrame` walks `foreach (var entry in m_entries.Values)` every frame, which grows `O(total distinct routed screen/camera/sky instances across all N visited worlds)` even though `m_residencies` itself shrinks back to active residencies.
- **Concrete failure scenario:**
  1. A joined client boots a complex world (`G_boot` static bake groups, `C_boot` dynamic copies) and plays in routed worlds across `N` zones over a multi-hour session.
  2. Every frame while `m_host` stands parked, the frame thread and `MeshPathBake` measure lane still pack, copy, dress, and measure the boot world's `G_boot` groups and `C_boot` copies (and keep its dressed `SdfMesh` claims live in host RAM), while `BeginFrame` scans every historical `routed$<digest>$...` entry in `m_entries`.
- **Suggested fix:**
  When `StandsParked` is `true` on `m_host`, let `WorldFramePresenter` film/place cameras and routes without copying `SdfFrame` or running `PublishCaptured` / `m_meshDresser.Dress` / `m_bake.PrepareFrame` until `m_host` wakes (`!StandsParked`). In `SdfWorldPasses`, track only entries holding a non-null `Residency` in a small active set (or prune retired `routed$...` entries not in the runtime's current `RenderGraphInstanceSet`) so `BeginFrame` never walks historical entries.

---

## Also Check

### 1. Do `SdfWorldPassesHostParkingLawTests` actually prove Invariants 1 to 3?

**No — both `[Fact]` laws in `tests/Puck.SdfVm.Tests/SdfWorldPassesHostParkingLawTests.cs:26-52` pass while Findings 1 through 6 are broken:**
1. **Invariant 1 gaps:** The rig (`lines 54-150`) passes `resolve: _ => null` and `instances: []`, exercising only `hostSeated: () => Seated`. It never tests non-seat views of the host (`composed.Camera` layouts, operator camera, 0-seat fallback, camera views, or portal windows via `WorldScreenBinder.Want`), cadence standing (`IsUnchanged`) on a rendered `"world"` view (`Finding 1`), or `PublishFarProduct` reading a parked host (`Finding 5`).
2. **Invariant 2 gaps:** `VirtualClock.ForDevice()` (`tests/Shared/VirtualClock.cs:44-49`) starts `1.0 s` past `0`, which masks `SightLetGo` passing sentinel `m_wantedAt == 0L` to `GetElapsedTime` (`Finding 8`). And because `instances` is `[]`, the rig never exercises an unseen behind-glass arrival render of `feed.Home` calling `PrepareRender` -> `Want` (`Finding 6`).
3. **Invariant 3 gaps:**
   - In `ASeatedHostStaysResidentAndParksOnceItsSeatLeavesAndWakesWhenItReturns` (`line 48`), the test mutates `rig.Seated = true` **before** `m_passes.BeginFrame`, whereas in production `WorldFramePresenter.Dress` updates `m_seatsHere` **inside** `CaptureForPack(host)` **after** `BeginFrame` has already checked `m_hostSeated()` and run `ParkUnobserved()`. That synthetic test order hides `Finding 3` completely.
   - The rig never calls `SdfWorldPasses.BuildAsync` or `SdfSkyEnvironmentPasses.BuildAsync`, missing `Finding 2` (`m_tablesBuilt` never reset in `Park()`).
   - At `lines 50-51`, the test asserts only `!rig.Host.IsParked` and `rig.Host.Tables is not null` — it never stages, renders, or asserts `rig.Host.Tables.BindsBackgroundWork`. In fact, at `line 51` of that passing test, **`rig.Host.Tables.BindsBackgroundWork` is `false` (`m_uploads == 0`)** because `SdfWorldPasses.cs:577` skipped `m_host` in `StageMinimum` (`Finding 4`).

### 2. Was a second mechanism added where one existed?

**Inside `SdfWorldResidency`, no; at the boundary between `SdfWorldPasses` and presentation, yes — and Findings 1, 3, 6, and 7 all come from that split:**
- **What stayed unified:** `SdfWorldResidency` uses the single `Sighted` / `SightLetGo` / `Want` / `Observe` / `StandsParked` / `Park()` state machine (`src/Puck.SdfVm/SdfWorldResidency.Parking.cs:80-188`), `ParkUnobserved()` (`src/Puck.SdfVm/SdfWorldPasses.cs:646-664`) judges `m_host` in the same loop as every other residency, `WorldScreenBinder.Want` (`src/Puck.World.Presentation/WorldScreenBinder.Nesting.cs:513-525`) maps `feed.Home` to `ViewHost`, and `StageOwedCopies` (`src/Puck.SdfVm/SdfWorldPasses.cs:789-795`) picks any unparked residency with tables.
- **Where a second mechanism crept in:** Every other sighted residency is wanted **in one place** — presentation sight (`WorldViewGraphHost.WantSightedWorlds` -> `WorldScreenBinder.Want`), never inside `SdfWorldPasses`. For `m_host`, the branch added **two host-only mechanisms inside `SdfWorldPasses`**:
  1. `Func<bool>? hostSeated` (`SdfWorldPasses.cs:62, 549-551`), coupled to `SeatsHere` from last frame's `Dress` (`WorldRenderRoot.cs:153`), which misses non-seat cameras (`Finding 1`) and lags by one frame (`Finding 3`).
  2. `if (ReferenceEquals(objA: residency, objB: m_host)) { residency.Want(consumer: instance, why: "rendered"); }` in `PrepareRender` (`SdfWorldPasses.cs:893`), which misses cadence-standing views (`Finding 1`) and wrongly keeps unseen arriving home portals (`feed.Home`) wanted every frame (`Finding 6`).
- **How to collapse back to one rule:** Keep `SdfWorldPasses` free of `hostSeated` and host-only `Want` in `PrepareRender`. In `WorldFramePresenter.PrepareGraph` / `WorldViewGraphHost` (before `BeginFrame` runs `ParkUnobserved`), want the residency of each **displayed root or camera view** (whether seat, named camera, operator camera, or 0-seat fallback, and whether `IsUnchanged` renders or stands), while behind-glass `session$...` views want their residency only through `WantSightedWorlds`.

---

## Invariants Checked and Found Holding

Where the findings above do not apply, the remaining parts of Invariants 1–6 hold:

1. **Invariant 1 (Reader paths that DO hold):**
   - **Sighted portal windows onto the boot world (`feed.Home`):** `WorldViewGraphHost.WantSightedWorlds` calls `binder.Want(view, consumer, why, metres)` for seen, small, unknown-sight, and walk-leading portals; `WorldScreenBinder.ResidencyOfFeed` (`src/Puck.World.Presentation/WorldScreenBinder.Nesting.cs:513-525`) resolves `feed.Home` to `ViewHost`, calling `ViewHost.Want(...)` and preventing parking while a portal onto home is sighted or approached.
   - **Non-host routed scenes and infinity layers:** Neither calls `JudgeBySight()` (`Sighted == false` unless behind a session glass), so `SdfWorldPasses.PrepareRead` (`src/Puck.SdfVm/SdfWorldPasses.cs:715`) calls `residency.Observe(reader: instance)` on every scheduled frame, **including cadence-standing (`IsUnchanged`) frames**.
   - **Convergence / frame captures:** `SdfWorldResidency.Park()` (`src/Puck.SdfVm/SdfWorldResidency.Parking.cs:164`) refuses to park when `HoldsFrame` is `true`, so an active screenshot or convergence capture on `m_host` is never parked mid-capture.

2. **Invariant 2 (Unobserved parking paths that DO hold):**
   - **No host exemption in `ParkUnobserved`:** `src/Puck.SdfVm/SdfWorldPasses.cs:646-664` iterates all `m_residencies.Keys` without skipping `m_host`; once `SightLetGo` holds and `UnobservedSeconds() >= PressedParkAfter` (`2.0 s` with exponential wake backoff up to `30.0 s`), `m_host.Park()` retires its `SdfWorldTables`, stops and unregisters `tables.GpuWork`, and after `ForgetLightingSeconds` (`60.0 s`) `Upkeep` -> `ForgetParkedLighting()` (`src/Puck.SdfVm/SdfWorldResidency.Parking.cs:194-205`) disposes the parked host's `SdfMeshIrradiance` host memory as well.
   - **Shared mesh-region copy staging no longer wakes a parked host:** `StageOwedCopies` (`src/Puck.SdfVm/SdfWorldPasses.cs:789-796`) checks `m_host is { IsReleased: false, IsParked: false, Tables: not null }` and falls back to another live residency when `m_host` is parked, so region copies owed by a routed world never call `m_host.Stage` (which would call `ClaimWake()`).

3. **Invariant 3 (Parked-resource safety paths that DO hold):**
   - **Deferred GPU retirement:** `Park()` (`src/Puck.SdfVm/SdfWorldResidency.Parking.cs:181-185`) stops background GPU clients, unregisters `GpuWork`, and hands `tables` to `device.Services.Retirement.Retire(item: tables)` rather than disposing synchronously, so in-flight submissions from earlier frames finish before buffers/sets are freed.
   - **Render, environment, picking, and console diagnostics on a parked host:**
     - Any scheduled render of `m_host` calls `PrepareRender` -> `Stage` (`src/Puck.SdfVm/SdfWorldResidency.cs:1025-1033`) or `BeginStage` (`1074-1079`) or `Staged` -> `StageLate` (`1102-1118`), each of which calls `ClaimWake()` before `Prepare`, and `Staged` throws by name (`line 1104`) rather than recording against `null` tables if pipeline compilation is still pending or refused.
     - `SdfSkyEnvironmentPasses` (`src/Puck.SdfVm/SdfSkyEnvironmentPasses.cs:81, 87`) skips `CaptureForReader` and returns `IsUnchanged == true` while `StandsParked` is `true`, and `SdfSkyEnvironmentRecorder` lends buffers via `GpuLentBuffer` (`lines 117-120`) and skips recording while `StandsParked` is `true`.
     - `SdfWorldPicker` (`src/Puck.SdfVm/SdfWorldPicker.cs`) reads CPU `Residency.Frame` (and for routed seats `WorldCursorFeed.Picking.cs` routes pointer rays to `TrySeatScene` -> the routed world's picker, never the parked boot world's).

4. **Invariant 4 (Settled-state checks when seats ARE routed and no root/camera displays host):**
   - When all local seats are genuinely presented in another world and nothing displays the boot world, `WorldScreenBinder.IsSettledSince`, `PendingReasonSince`, `PendingBakeSummary`, and `PendingMeshResidency` (`src/Puck.World.Presentation/WorldScreenBinder.Device.Bakes.cs:29-41, 66-85, 112-122, 142-148`) and `WorldMeasurementState.PartialReason` (`src/Puck.World.Presentation/WorldMeasurementState.cs:40-58`) skip `ViewHost` **only** while `HostStandsAside` (`StandsParked && SeatsHere == 0`) holds, while still checking every active `m_routedResidencies`, `m_viewResidencies`, and `InfinityEntries()` residency (`ViewsBake()`, `PendingMeshesIn()`, and `!node.MeshPathBake.Driven`). As soon as `Want` claims a wake on `ViewHost`, `m_wakeOwed` turns `true`, `StandsParked` (`m_parked && !m_wakeOwed`) immediately turns `false`, and `HostStandsAside` turns `false` before `EnsureTables` even runs.

5. **Invariant 5 (Same-thread access for `SeatsHere` and `ParkUnobserved`):**
   - `HostLoop` runs control-phase readiness/settled polls (`WorldRenderProbe.IsReady`, `WorldScreenBinder.IsSettledSince`, `WorldMeasurementState.PartialReason`) and `ProduceFrame` (`PrepareGraph`, `SdfWorldPasses.BeginFrame`, `ParkUnobserved`, `WorldFramePresenter.Dress`) sequentially on the single pump/frame thread, and `m_seatsHere` uses `Volatile.Read` / `Volatile.Write` (`src/Puck.World.Client/WorldFramePresenter.Routed.cs:26`, `WorldFramePresenter.cs:2298`). There is no cross-thread race on `m_seatsHere` itself (only the intra-thread frame-order inversion in Finding 3 and the thread-pool `Tables` race in Finding 2).

6. **Invariant 6 (Active-residency and seat scaling that DOES hold):**
   - `m_seatRoutes` (`src/Puck.World.Client/WorldFramePresenter.Routed.cs:19`, `WorldFramePresenter.cs:2290-2298`) is fixed at `PlayerRoster.MaxSlots` (`4`), and `SeatsHere` is `O(1)`.
   - Departed routed worlds are retired immediately in `WorldFramePresenter.RetireRoutedScenes()` (`WorldFramePresenter.Routed.cs:185-198`), disposed in `WorldScreenBinder.ReconcileRoutedResidencies()` (`WorldScreenBinder.Device.Routed.cs:199-225`), and removed from `SdfWorldPasses.m_residencies` via `Unhold` (`src/Puck.SdfVm/SdfWorldPasses.cs:525-530, 1015-1027`), so every loop over `m_residencies.Keys` (`Upkeep`, `Begin`, `ParkUnobserved`, wake scan, minimum scan, `StageOwedCopies`) is linear in **currently active** residencies, not in total historical worlds `N` visited.
