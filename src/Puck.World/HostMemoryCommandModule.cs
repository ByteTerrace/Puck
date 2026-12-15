using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Text;
using System.Text.Json;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Commands;
using Puck.Abstractions.Memory;
using Puck.Hosting;
using Puck.Hosting.Jobs;

namespace Puck.World;

/// <summary>
/// The host process's memory read-back: <c>host.memory</c> echoes the process's working set and private bytes beside
/// the managed heap the last garbage collection left (its size, committed and fragmented bytes, and each generation's
/// size: gen0, gen1, gen2, the large and the pinned object heaps) and the bytes every thread has allocated so far, so the managed share of a large working set is read
/// apart from native, mapped and driver memory, then the process uptime and what the JIT has compiled so far (methods,
/// IL bytes, compilation time), which read at boot give its first-use JIT cost. Between them it measures the process
/// account and prints each pool's physical rows, which alone add, with the parts their owners name and their residuals
/// (<see cref="MemoryAccount.ReadPools"/>), and the device memory the owner families hold. <c>host.memory collect</c> first runs a
/// full blocking collection that compacts the large object heap, so the heap it reports is what is still reachable.
/// Presentation-independent; it reads the process, never the simulation.
/// </summary>
internal sealed class HostMemoryCommandModule(IAllocator allocator, IEnumerable<IWorkCounterSource> sources) : ICommandModule {
    private readonly IWorkCounterSource[] m_memorySources = [.. sources.Where(predicate: static source => WorkCounterReport.Matches(name: source.Name, filter: "memory")).OrderBy(static source => source.Name, StringComparer.Ordinal)];

    private static string Commitment(long? driver, MemoryAdmissionReading? host = null) {
        host ??= MemoryAccount.Shared.ReadAdmission(pool: PhysicalMemory.Host);
        return string.Create(CultureInfo.InvariantCulture, $"driver-nonresident={Bytes(bytes: driver)} private-resident-peak={host.PrivateResidentPeak} private-commit-peak={host.PrivateCommitPeak} held-at-commit-peak={host.HeldAtCommitPeak} device-at-commit-peak={host.DeviceAtCommitPeak} device-commit-growth={host.DeviceCommitGrowth}");
    }

    private string DescribeOwners(int limit, long? driver) {
        var snapshot = MemoryAccount.Shared.ReadOwners();
        var account = snapshot.Account;
        var owners = snapshot.Owners.OrderByDescending(keySelector: static owner => owner.Owned)
            .ThenByDescending(keySelector: static owner => owner.Reserved).ThenBy(static owner => owner.Name, StringComparer.Ordinal).ToArray();
        var shown = ((limit == 0) ? owners.Length : Math.Min(val1: limit, val2: owners.Length));
        var text = new StringBuilder();

        text.Append(CultureInfo.InvariantCulture, $"[host.memory: charged/reserved owners shown={shown} total={owners.Length} {Commitment(driver)} | account bytes owned={account.Owned} live={account.Live} cached={account.Cached} retirement={account.Retirement} metadata={account.Metadata} reserved={account.Reserved} budget={account.Budget} headroom={account.Headroom}\n");
        for (var index = 0; (index < shown); index++) {
            var owner = owners[index];

            text.Append(CultureInfo.InvariantCulture, $"owner {JsonSerializer.Serialize(owner.Name)} category={owner.Category} pool={PoolName(pool: owner.Pool)} admitted={(owner.Observed ? "no" : "yes")} {(owner.Row ? "row=device-blocks" : $"names native-allocator={owner.Rows.NativeAllocator} native-direct={owner.Rows.NativeDirect} managed={owner.Rows.Managed} device-blocks={owner.Rows.DeviceBlocks}")} owned={owner.Owned} reserved={owner.Reserved} peak-owned={owner.PeakOwned} reservation-peak={owner.ReservationPeak} disposed={owner.Disposed.ToString().ToLowerInvariant()} class={MemoryClasses.NameOf(memoryClass: owner.Class)} allowance={owner.Allowance.ToString().ToLowerInvariant()}\n");
        }
        var omittedOwned = 0L;
        var omittedReserved = 0L;

        for (var index = shown; (index < owners.Length); index++) {
            omittedOwned += owners[index].Owned;
            omittedReserved += owners[index].Reserved;
        }
        text.Append(CultureInfo.InvariantCulture, $"omitted owners={(owners.Length - shown)} owned={omittedOwned} reserved={omittedReserved}\n");
        foreach (var source in m_memorySources) { WorkCounterReport.AppendSection(builder: text, source: source); }
        text.Append(value: "Backend counters are separate observations; host-visible-device-local bytes are a subset of device-local bytes, and host-visible bytes are disjoint from both. An owner names part of the rows it lists; a row=device-blocks owner is a segment's physical row. The pools' physical rows, which alone add, are in host.memory.]");
        return text.ToString();
    }
    // Every charged or reserved owner summed by its name and pool, most owned first: the census owners reads row by row,
    // where thousands of owners of one name (a published mesh's payload each) are each too small to be listed.
    private string DescribeOwnerNames(int limit, long? driver) {
        var snapshot = MemoryAccount.Shared.ReadOwners();
        var names = snapshot.Owners
            .GroupBy(keySelector: static owner => (owner.Name, owner.Pool, owner.Allowance))
            .Select(selector: static group => (group.Key.Name, group.Key.Pool, group.Key.Allowance, Count: group.Count(), Owned: group.Sum(selector: static owner => owner.Owned), Reserved: group.Sum(selector: static owner => owner.Reserved), Allocator: group.Sum(selector: static owner => owner.Rows.NativeAllocator), Direct: group.Sum(selector: static owner => owner.Rows.NativeDirect), Managed: group.Sum(selector: static owner => owner.Rows.Managed)))
            .OrderByDescending(keySelector: static name => name.Owned).ThenByDescending(keySelector: static name => name.Reserved).ThenBy(static name => name.Name, StringComparer.Ordinal)
            .ToArray();
        var shown = ((limit == 0) ? names.Length : Math.Min(val1: limit, val2: names.Length));
        var text = new StringBuilder();

        var account = snapshot.Account;
        var native = ((allocator as IAllocatorStatistics)?.ReadStatistics() ?? default);
        var host = MemoryAccount.Shared.ReadAdmission(pool: PhysicalMemory.Host);

        // The allocator and pool figures ride the header alongside the driver-only walk,
        // so a reader that takes this census repeatedly (puck bench startup --bake) pairs each with the peak it was taken near.
        text.Append(CultureInfo.InvariantCulture, $"[host.memory: owners by name shown={shown} total={names.Length} owners={snapshot.Owners.Count} | account bytes live={account.Live} reserved={account.Reserved} cached={account.Cached} allocator-stats-committed={native.Committed} allocator-stats-committed-peak={native.CommittedPeak} pool-held={host.Held} pool-peak={host.Peak} {Commitment(driver, host)}\n");
        for (var index = 0; (index < shown); index++) {
            var name = names[index];

            text.Append(CultureInfo.InvariantCulture, $"name {JsonSerializer.Serialize(name.Name)} pool={PoolName(pool: name.Pool)} allowance={name.Allowance.ToString().ToLowerInvariant()} owners={name.Count} owned={name.Owned} reserved={name.Reserved} native-allocator={name.Allocator} native-direct={name.Direct} managed={name.Managed}\n");
        }
        text.Append(CultureInfo.InvariantCulture, $"omitted names={(names.Length - shown)} owned={names.Skip(count: shown).Sum(selector: static name => name.Owned)}]");

        return text.ToString();
    }
    // Every family's device memory, most held first (or, at the peak, most held when its segment last stood at its peak):
    // the census the pools' reading cuts to its largest rows.
    private string DescribeFamilies(int limit, bool atPeak, long? driver) {
        var families = ReadFamilies(atPeak: atPeak);
        var shown = ((limit == 0) ? families.Length : Math.Min(val1: limit, val2: families.Length));
        var text = new StringBuilder();
        long held = 0, peak = 0, omitted = 0, omittedPeak = 0;

        foreach (var (_, row) in families) {
            held += row.Held;
            peak += row.AtSegmentPeak;
        }
        text.Append(CultureInfo.InvariantCulture, $"[host.memory: device memory families shown={shown} total={families.Length} held={held} at-peak={peak} {Commitment(driver)}{(atPeak ? " (most held at the segment's peak first)" : string.Empty)}\n");
        for (var index = 0; (index < shown); index++) {
            var (backend, row) = families[index];

            text.Append(CultureInfo.InvariantCulture, $"family {backend}.{row.Segment.Name} {JsonSerializer.Serialize(row.Family)} held={row.Held} at-peak={row.AtSegmentPeak} peak={row.Peak} allocated={row.Allocated} released={row.Released}\n");
        }
        for (var index = shown; (index < families.Length); index++) {
            omitted += families[index].Row.Held;
            omittedPeak += families[index].Row.AtSegmentPeak;
        }
        text.Append(CultureInfo.InvariantCulture, $"omitted families={(families.Length - shown)} held={omitted} at-peak={omittedPeak}\n");
        foreach (var reservation in MemoryAccount.Shared.ReadReservations()) {
            text.Append(CultureInfo.InvariantCulture, $"reservation {PoolName(pool: reservation.Pool)} {JsonSerializer.Serialize(reservation.Owner)} class={MemoryClasses.NameOf(memoryClass: reservation.Class)} peak={reservation.Peak} held={reservation.Held} promised={reservation.Promised} floor={reservation.Floor} stepped={reservation.Stepped} step-downs={reservation.StepDowns}\n");
        }
        text.Append(value: "A family is an owner without its instance, then the part: every instance of one graph or residency adds into one row, and the room shared blocks hold unplaced is no family's (host.memory's device-blocks residual). at-peak is what a family held when its segment last stood at the most it ever held, read within a mebibyte of that moment; peak is the family's own most, at a moment of its own. A reservation is an owner's promise in a pool before its resources exist: its families together hold held, and promised is the part of peak the pool counts as promised until they do.]");

        return text.ToString();
    }
    // The families every device ledger names, most held first (or most held at their segment's peak), then by name.
    private (string Backend, GpuFamilyLedger Row)[] ReadFamilies(bool atPeak = false) => [.. m_memorySources.OfType<GpuDeviceMemoryWork>()
        .SelectMany(selector: static work => work.ReadFamilies().Select(selector: row => (work.Backend, Row: row)))
        .OrderByDescending(keySelector: entry => (atPeak ? entry.Row.AtSegmentPeak : entry.Row.Held)).ThenBy(keySelector: static entry => entry.Row.Family, comparer: StringComparer.Ordinal)];
    private static string Mebibytes(long bytes) =>
        (bytes / (1L << 20)).ToString(provider: CultureInfo.InvariantCulture);
    private static string PoolName(PhysicalMemory pool) => ((pool == PhysicalMemory.Device) ? "device" : "host");
    private static string Bytes(long? bytes) => ((bytes is { } value) ? value.ToString(provider: CultureInfo.InvariantCulture) : "none");
    private static string Bytes(ulong? bytes) => ((bytes is { } value) ? value.ToString(provider: CultureInfo.InvariantCulture) : "none");

    // The most family rows a reading prints; the rest are summed on one line.
    private const int FamilyRows = 16;
    // The most takers of a pool's over-limit grants a reading names, most bytes first; the rest are counted.
    private const int OverLimitTakerRows = 8;

    // What the host held at a peak's sample, by who names it (MemoryPeakSplit).
    private static void AppendSplit(StringBuilder text, string name, MemoryPeakSplit split) =>
        text.Append(CultureInfo.InvariantCulture, $" {name}=[held:{split.Held},authoring:{split.Authoring},authoring-promised:{split.AuthoringPromised},play:{split.Play},host-device-blocks:{split.HostDeviceBlocks},unnamed:{split.Unnamed},allocator-committed:{split.AllocatorCommitted},allocator-unnamed:{split.AllocatorUnnamed},managed:{split.ManagedCommitted}]");
    // One pool and its physical rows: each row's bytes, the part its owners name and its residual.
    private static void AppendPool(StringBuilder text, MemoryPoolReading pool, string note) {
        var admission = pool.Admission;

        text.Append(CultureInfo.InvariantCulture, $" | pool {PoolName(pool: pool.Pool)} physical={pool.Physical} complete={(pool.Complete ? "yes" : "no")} budget={Bytes(bytes: pool.Budget)} spend-limit={Bytes(bytes: pool.SpendLimit)} held={admission.Held} peak={admission.Peak} retired={admission.Retired} promised={admission.Promised} room={Bytes(bytes: admission.Room)} over-limit={admission.OverLimit} alone={admission.Alone} overrun={admission.Overrun} overrun-charges={admission.OverrunCharges} authoring-waits={admission.AuthoringWaits} over-limit-grants={admission.OverLimitGrants} over-limit-granted-bytes={admission.OverLimitBytes} refusals={admission.Refusals} device-refusals={admission.DeviceRefusals} step-downs={admission.StepDowns} pressure-trims={admission.PressureTrims} pressure-marks={admission.PressureMarks} floors={admission.Floor} admitted={pool.Admitted} reserved={pool.Reserved}{note}");
        if (pool.Pool == PhysicalMemory.Host) {
            // Commit apart from the pool's resident rows: the system's charge against its limit, which the machine limit
            // already takes the smaller of with the free physical memory (HostMemory.AdmissibleBytes); none where the
            // system enforces no limit (Linux unless strict overcommit).
            var commit = Puck.Hosting.HostMemory.CommitBytes();

            text.Append(CultureInfo.InvariantCulture, $" bar={Bytes(bytes: admission.Bar)} bar-held={admission.BarHeld} bar-peak={admission.BarPeak} private-resident-peak={admission.PrivateResidentPeak} private-commit-peak={admission.PrivateCommitPeak} held-at-commit-peak={admission.HeldAtCommitPeak} device-at-commit-peak={admission.DeviceAtCommitPeak} device-commit-growth={admission.DeviceCommitGrowth} private-beyond-held={admission.PrivateBeyondHeld} play-beyond-held={admission.PlayBeyondHeld} machine-limit={Bytes(bytes: admission.MachineLimit)} machine-low-memory={(admission.MachineLowMemory ? "yes" : "no")} commit-charge={Bytes(bytes: commit?.Charge)} commit-limit={Bytes(bytes: commit?.Limit)} authoring={(admission.AuthoringOnPlayBar ? "on-play-bar" : "apart")} authoring-held={admission.AuthoringHeld} authoring-promised={admission.AuthoringPromised} authoring-room={Bytes(bytes: admission.AuthoringRoom)} authoring-margin={MemoryAccount.Shared.AuthoringMargin} authoring-budget={Bytes(bytes: admission.AuthoringBudget)} authoring-slots=[{admission.AuthoringSlots}] authoring-carvings={admission.Carvings} authoring-reclaims={MemoryAccount.Shared.Reclaims}");
        }
        if (pool.Pool == PhysicalMemory.Host) {
            text.Append(CultureInfo.InvariantCulture, $" authoring-budget-peak={admission.AuthoringBudgetPeak} pool-resizes={admission.PoolResizes} past-pool={admission.PastPool} past-pool-largest={admission.PastPoolLargest}");
            AppendSplit(text: text, name: "private-resident-peak-split", split: admission.PrivateResidentPeakSplit);
            AppendSplit(text: text, name: "allocator-peak-split", split: admission.AllocatorPeakSplit);
        }
        if (admission.LastRefusedOwner is { } owner) { text.Append(CultureInfo.InvariantCulture, $" last-refused-owner={owner}"); }
        if (admission.RefusedBy.Count > 0) {
            text.Append(value: " refused-by=");
            for (var index = 0; (index < Math.Min(val1: admission.RefusedBy.Count, val2: OverLimitTakerRows)); index++) {
                text.Append(CultureInfo.InvariantCulture, $"{((index > 0) ? "," : string.Empty)}{admission.RefusedBy[index].Owner}:{admission.RefusedBy[index].Refusals}");
            }
        }
        if (admission.OverLimitTakers.Count > 0) {
            text.Append(value: " over-limit-by=");
            for (var index = 0; (index < Math.Min(val1: admission.OverLimitTakers.Count, val2: OverLimitTakerRows)); index++) {
                var taker = admission.OverLimitTakers[index];

                text.Append(CultureInfo.InvariantCulture, $"{((index == 0) ? string.Empty : ",")}{taker.Taker}:{taker.Grants}/{taker.Bytes}");
            }
            if (admission.OverLimitTakers.Count > OverLimitTakerRows) { text.Append(CultureInfo.InvariantCulture, $",+{admission.OverLimitTakers.Count - OverLimitTakerRows}"); }
        }
        text.Append(CultureInfo.InvariantCulture, $" | classes {PoolName(pool: pool.Pool)}");
        for (var index = 0; (index < MemoryClasses.Count); index++) {
            text.Append(CultureInfo.InvariantCulture, $" {MemoryClasses.NameOf(memoryClass: ((MemoryClass)index))}={admission.ClassHeld[index]}+{admission.ClassPromised[index]}");
        }
        foreach (var row in pool.Rows) {
            text.Append(CultureInfo.InvariantCulture, $" | row {PoolName(pool: row.Pool)}.{row.Name} bytes={Bytes(bytes: row.Bytes)} named={row.Named} residual={Bytes(bytes: row.Residual)} ({ResidualName(row: row)})");
        }
    }
    // What a row's residual is.
    private static string ResidualName(MemoryRowReading row) => row.Backing switch {
        MemoryBacking.DeviceBlocks => "residual: room inside shared blocks and emptied blocks kept for reuse",
        MemoryBacking.NativeAllocator => "the arenas' resident pages; residual: allocator slack, metadata, freed pages not yet given back and unnamed native payloads",
        MemoryBacking.NativeDirect => "the owners' charges are the row",
        MemoryBacking.Managed => "residual: unnamed managed tenants, kept pool arrays and fragmentation",
        _ when (row.Name == MemoryAccount.MappedRow) => "the walk's resident mapped views no backend mapped: the runtime's, the drivers' and other libraries' sections and files; walk-mapped-by names them",
        _ => "the walk's private resident bytes less its driver-mapped views, the private allocations holding a backend's mapped view and the allocator, native-direct and managed rows: code and loader heaps, stacks, the driver's own memory",
    };
    // The walk's mapped views by what they hold, the largest, the directories of the files they map, and the allocations
    // and views holding a backend's mapped view by its family: what names the mapped row and what the device-blocks rows
    // already charge.
    private static void AppendMapped(StringBuilder text, ProcessMemoryWalk walk) {
        if (walk.MappedByKind.Count > 0) {
            text.Append(value: " | walk-mapped-by");
            foreach (var each in walk.MappedByKind) {
                text.Append(CultureInfo.InvariantCulture, $" {KindName(kind: each.Kind)}:views={each.Views},committed={each.Committed},resident={each.Resident},locked={each.Locked},shared={each.Shared},owned={each.Owned}");
            }
            text.Append(value: " (file: a file's contents; graphics: a paging-file section mapped write-combined or uncached, a driver's view of memory a device uses; executable: code a runtime writes through a second view; section: other shared memory; locked: pages locked in memory, as a driver locks what a device reads or writes; shared: pages another process holds too; owned: in a view a backend mapped)");
        }
        if (walk.LargestMapped.Count > 0) {
            text.Append(value: " | walk-mapped-largest");
            foreach (var each in walk.LargestMapped) {
                text.Append(CultureInfo.InvariantCulture, $" 0x{each.Base:X}:{KindName(kind: each.Kind)},reserved={each.Reserved},committed={each.Committed},resident={each.Resident},locked={each.Locked}{((each.File is { } file) ? $",file={file}" : string.Empty)}{((each.Owner is { } owner) ? $",owner={owner}" : string.Empty)}");
            }
        }
        if (walk.MappedDirectories.Count > 0) {
            text.Append(value: " | walk-mapped-files");
            foreach (var each in walk.MappedDirectories) {
                text.Append(CultureInfo.InvariantCulture, $" {each.Directory}:views={each.Views},committed={each.Committed},resident={each.Resident}");
            }
        }
        if (walk.Owned.Count > 0) {
            text.Append(value: " | walk-backend-views");
            for (var index = 0; (index < Math.Min(val1: FamilyRows, val2: walk.Owned.Count)); index++) {
                var each = walk.Owned[index];

                text.Append(CultureInfo.InvariantCulture, $" {each.Name}:{MemoryName(memory: each.Memory)},allocations={each.Allocations},committed={each.Committed},resident={each.Resident}");
            }
            if (walk.Owned.Count > FamilyRows) { text.Append(CultureInfo.InvariantCulture, $" omitted={walk.Owned.Count - FamilyRows}"); }
            text.Append(value: " (the allocations and views holding a view a backend mapped, by its family and the memory it lies in: device blocks the ledgers charge)");
        }
    }
    private static string KindName(MappedViewKind kind) => kind switch {
        MappedViewKind.File => "file",
        MappedViewKind.Graphics => "graphics",
        MappedViewKind.Executable => "executable",
        _ => "section",
    };
    private static string MemoryName(HostViewMemory memory) => memory switch {
        HostViewMemory.Private => "private",
        HostViewMemory.DriverMapped => "driver-mapped",
        _ => "mapped",
    };
    // The pools, their physical rows and residuals, the host sample, the device reading the account last recorded, and
    // each segment's API figures beside the bytes the backend's ledger placed in it; a segment's usage past its ledger row
    // is driver, swapchain and uncounted memory.
    private string DescribePools(HostMemorySample sample) {
        MemoryAccount.Shared.Measure(sample: sample);
        var pools = MemoryAccount.Shared.ReadPools();
        var reading = pools.DeviceReading;
        var unified = (reading.Layout?.UnifiedMemory ?? false);
        var works = m_memorySources.OfType<GpuDeviceMemoryWork>().ToArray();
        var ledgers = works.SelectMany(selector: static work => work.ReadSegments().Select(selector: row => (work.Backend, Row: row))).ToArray();
        var families = ReadFamilies();
        var text = new StringBuilder();

        AppendPool(note: (unified ? " unified=yes (the device's segments lie in this pool and are counted once)" : string.Empty), pool: pools.Host, text: text);
        if (pools.Device is { Present: true } device) {
            AppendPool(note: string.Empty, pool: device, text: text);
        } else {
            text.Append(CultureInfo.InvariantCulture, $" | pool device absent ({(unified ? "unified memory: one pool" : $"device reading {reading.State.ToString().ToLowerInvariant()}")})");
        }
        text.Append(CultureInfo.InvariantCulture, $" | sample age={(((long?)pools.SampleAge?.TotalMilliseconds)?.ToString(provider: CultureInfo.InvariantCulture) ?? "none")}ms managed-collection={sample.ManagedCollection.ToString(provider: CultureInfo.InvariantCulture)} negative-residuals={pools.NegativeResiduals}");
        if (sample.Walk is null) { text.Append(value: " | walk driver-nonresident=unavailable"); }
        if (sample.Walk is { } walk) {
            text.Append(CultureInfo.InvariantCulture, $" | walk private={walk.PrivateBytes} ({(walk.PrivateCommitted ? "committed" : "resident anonymous and swap")}) resident={Bytes(bytes: walk.PrivateResident)} driver-mapped={walk.DriverMappedBytes} resident={Bytes(bytes: walk.DriverMappedResident)} driver-nonresident={Bytes(bytes: walk.DriverMappedBytes - walk.DriverMappedResident)} mapped={walk.MappedBytes} resident={Bytes(bytes: walk.MappedResident)} image={walk.ImageBytes} resident={Bytes(bytes: walk.ImageResident)} regions={walk.Regions} mapped-unowned-resident={Bytes(bytes: walk.MappedUnownedResident)}; host rows in private resident less driver-mapped resident: native-allocator, native-direct, managed and runtime-and-driver; driver-mapped is the host's write-combined and uncached views of graphics allocations, counted as device blocks; mapped-unowned is the mapped row");
            if (walk.NativeHeaps is { } heaps) {
                text.Append(CultureInfo.InvariantCulture, $" | nt-heaps count={heaps.Count} allocated={heaps.Allocated} committed={heaps.Committed} (HeapAlloc's heaps: the CRT's, the loader's and native libraries'; part of runtime-and-driver)");
            }
            if (walk.PrivateBySize.Count > 0) {
                text.Append(value: " | private-by-reservation");
                foreach (var each in walk.PrivateBySize) {
                    text.Append(CultureInfo.InvariantCulture, $" {((each.ReservedAtMost == long.MaxValue) ? "larger" : $"<={each.ReservedAtMost}B")}:allocations={each.Allocations},committed={each.Committed},resident={each.Resident}");
                }
                text.Append(value: " (ordinary private memory by the range each allocation reserves: the collector's and the native allocator's arenas reserve gibibytes)");
            }
            if (walk.LargestPrivate.Count > 0) {
                text.Append(value: " | private-largest");
                foreach (var each in walk.LargestPrivate) {
                    text.Append(CultureInfo.InvariantCulture, $" 0x{each.Base:X}:reserved={each.Reserved},committed={each.Committed},resident={each.Resident}{(each.Allocator ? ",allocator" : string.Empty)}");
                }
            }
            if (walk.AllocatorResident is { } arenas) {
                text.Append(CultureInfo.InvariantCulture, $" | allocator-arenas committed={Bytes(bytes: walk.AllocatorCommitted)} resident={arenas} (the native allocator's arenas by their pages; the native-allocator row reads the resident bytes)");
            }
            AppendMapped(text: text, walk: walk);
        } else {
            text.Append(value: " | walk none (this platform cannot be walked)");
        }
        text.Append(CultureInfo.InvariantCulture, $" | device reading={reading.State.ToString().ToLowerInvariant()} serial={reading.Serial} estimated={(reading.Estimated ? "yes" : "no")}");
        for (var index = 0; (index < reading.Segments.Count); index++) {
            var segment = reading.Segments[index];
            var limit = ((index < pools.SegmentLimits.Count) ? pools.SegmentLimits[index].SpendLimit : (long?)null);
            var ledger = ledgers.Where(predicate: entry => (entry.Row.Segment == segment.Segment)).Select(selector: static entry => entry.Row).FirstOrDefault();
            var beyond = ((segment.Usage is { } usage) ? (long?)(((long)usage) - ledger.Held) : null);

            text.Append(CultureInfo.InvariantCulture, $" | segment {segment.Segment.Name} pool={PoolName(pool: segment.Segment.Pool)} budget={segment.Budget} spend-limit={Bytes(bytes: limit)} usage={Bytes(bytes: segment.Usage)} available-for-reservation={Bytes(bytes: segment.AvailableForReservation)} reservation={Bytes(bytes: segment.CurrentReservation)} ledger-held={ledger.Held} usage-beyond-ledger={Bytes(bytes: beyond)}");
        }
        foreach (var segment in pools.SegmentAdmissions) {
            text.Append(CultureInfo.InvariantCulture, $" | admission {segment.Backend}.{segment.Segment.Name} pool={PoolName(pool: segment.Segment.Pool)} limit={Bytes(bytes: segment.Limit)} refused-limit={Bytes(bytes: segment.RefusedLimit)} held={segment.Held} peak={segment.Peak} promised={segment.Granted}");
        }
        foreach (var (backend, row) in ledgers) {
            text.Append(CultureInfo.InvariantCulture, $" | ledger {backend}.{row.Segment.Name} pool={PoolName(pool: row.Segment.Pool)} held={row.Held} named={row.Named} residual={row.Residual} peak={row.Peak} allocated={row.Allocated} released={row.Released} placement-disagreements={row.Disagreements}");
        }
        for (var index = 0; (index < Math.Min(val1: FamilyRows, val2: families.Length)); index++) {
            var (backend, row) = families[index];

            text.Append(CultureInfo.InvariantCulture, $" | family {backend}.{row.Segment.Name} {row.Family} held={row.Held} peak={row.Peak} allocated={row.Allocated} released={row.Released}");
        }
        if (families.Length > FamilyRows) {
            var rest = families.AsSpan(start: FamilyRows);
            long held = 0, allocated = 0, released = 0;

            foreach (var (_, row) in rest) { held += row.Held; allocated += row.Allocated; released += row.Released; }
            text.Append(CultureInfo.InvariantCulture, $" | families omitted={rest.Length} held={held} allocated={allocated} released={released}");
        }

        return text.ToString();
    }
    // The operating system's figures for the process, in bytes. Reading them parses the process's status, and on Linux
    // every thread's, so they are read beside the walk, off the pump.
    // PrivateResident is the reading the account's host bar reads (HostMemory.PrivateResidentBytes): the private working set
    // on Windows, resident anonymous and shared memory on Linux; null where it cannot be read.
    // Held is what the process holds as its own (HostMemory.HeldBytes), which the account's beyond figure reads, and
    // SharedCommit the commit of the paging file's sections it maps; null where they cannot be read.
    private readonly record struct ProcessFigures(long WorkingSet, long PeakWorkingSet, long Private, long? PrivateResident, long? Held, long? SharedCommit, TimeSpan Uptime);
    private readonly record struct Taken(HostMemorySample Sample, ProcessFigures Process);

    // Walks the process and reads its figures, on whichever thread the answer is taken on.
    private Taken Take() {
        var sample = HostMemorySample.Take(allocator: allocator, walk: true);
        using var process = Process.GetCurrentProcess();

        return new(Sample: sample, Process: new(Held: Puck.Hosting.HostMemory.HeldBytes(processId: Environment.ProcessId), PeakWorkingSet: process.PeakWorkingSet64, Private: process.PrivateMemorySize64, PrivateResident: Puck.Hosting.HostMemory.PrivateResidentBytes(processId: Environment.ProcessId), SharedCommit: Puck.Hosting.HostMemory.SharedCommitBytes(processId: Environment.ProcessId), Uptime: (DateTime.Now - process.StartTime), WorkingSet: process.WorkingSet64));
    }
    // One line: the process, then the managed heap as the last collection left it, in MiB, then the account measured
    // with the sample.
    private string Describe(Taken taken) {
        var (sample, process) = (taken.Sample, taken.Process);
        var info = GC.GetGCMemoryInfo(kind: GCKind.Any);
        var generations = info.GenerationInfo;
        var names = new[] { "gen0", "gen1", "gen2", "loh", "poh" };
        var parts = new string[names.Length];

        for (var index = 0; (index < names.Length); index++) {
            parts[index] = $"{names[index]}={((index < generations.Length) ? Mebibytes(bytes: generations[index].SizeAfterBytes) : "0")}";
        }

        var heap = string.Join(separator: ' ', value: parts);
        var uptime = process.Uptime;
        var account = MemoryAccount.Shared.Read();
        var native = ((allocator as IAllocatorStatistics)?.ReadStatistics() ?? default);
        var accounting = string.Create(CultureInfo.InvariantCulture, $" | account bytes live={account.Live} reserved={account.Reserved} cached={account.Cached} retirement={account.Retirement} metadata={account.Metadata} budget={account.Budget} headroom={account.Headroom} allocator-stats-committed={native.Committed} allocator-stats-committed-peak={native.CommittedPeak} allocator-stats-reserved={native.Reserved} managed-committed={info.TotalCommittedBytes} process-private={process.Private} process-private-resident={Bytes(bytes: process.PrivateResident)} process-held={Bytes(bytes: process.Held)} process-shared-commit={Bytes(bytes: process.SharedCommit)} deferred-trims={MemoryAccount.Shared.DeferredTrims}");

        return string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"[host.memory: process ws={Mebibytes(bytes: process.WorkingSet)} peak-ws={Mebibytes(bytes: process.PeakWorkingSet)} private={Mebibytes(bytes: process.Private)} MiB uptime={((long)uptime.TotalMilliseconds)}ms | managed heap={Mebibytes(bytes: info.HeapSizeBytes)} committed={Mebibytes(bytes: info.TotalCommittedBytes)} fragmented={Mebibytes(bytes: info.FragmentedBytes)} {heap} MiB pinned-objects={info.PinnedObjectsCount} allocated-bytes={GC.GetTotalAllocatedBytes(precise: false)} collections gen0={GC.CollectionCount(generation: 0)} gen1={GC.CollectionCount(generation: 1)} gen2={GC.CollectionCount(generation: 2)} last={info.Generation}{(info.Compacted ? " compacted" : string.Empty)}{accounting}{DescribePools(sample: sample)} | jit methods={System.Runtime.JitInfo.GetCompiledMethodCount()} il={Mebibytes(bytes: System.Runtime.JitInfo.GetCompiledILBytes())} MiB compile={((long)System.Runtime.JitInfo.GetCompilationTime().TotalMilliseconds)}ms]"
        );
    }

    private CommandResult Answer(CommandContext context) => Answer<Taken>(context, Take, Describe);

    // Answers with the account measured by a sample that walks the process's address space. The walk costs a system
    // call per region and per quarter gibibyte committed, hundreds of milliseconds in a large process, so it runs on a
    // pool thread and the answer is composed on the pump once it completes: the frame the console drain runs in never
    // waits for it. A settling session is answered when the answer settles, and holds its own next line behind it; a
    // session that settles nothing holds until the walk completes and then publishes the answer. A line no session
    // carries walks where it runs.
    [OffPool(reason: OffPoolReason.Tool)]
    private static CommandResult Answer<T>(CommandContext context, Func<T> take, Func<T, string> describe) {
        if (context.TextSession is not { } session) {
            return new CommandResult(Output: describe(take()));
        }

        var walk = Task.Run(function: take);

        if (!session.SettlesResults) {
            session.HoldWhile(
                hold: () => !walk.IsCompleted,
                // The hold releases early only once the walk has completed, so a release before the deadline reads it.
                released: deadlinePassed => ((!deadlinePassed && (walk is { IsCompleted: true } walked))
                    ? new CommandResult(Output: describe(walked.GetAwaiter().GetResult()))
                    : CommandResult.Error(output: "[host.memory: the process walk was still running when this call's answer was due; ask again]")),
                publishResult: true
            );

            return new CommandResult(Output: "[host.memory: walking the process]");
        }

        var settlement = new CommandSettlement();

        session.CompleteOnPump(
            done: () => walk.IsCompleted,
            complete: () => settlement.Settle(result: (walk.IsCompletedSuccessfully
                ? new CommandResult(Output: describe(walk.Result))
                : CommandResult.Error(output: $"[host.memory: the process walk failed: {walk.Exception?.GetBaseException().Message}]")))
        );

        return CommandResult.Settling(settlement: settlement);
    }

    private static readonly CommandForms HostMemoryForms = CommandForms.Of("host.memory", "owners [limit]", "names [limit]", "families [limit]", "peak [limit]", "collect", "budget [host|device] <bytes|auto>");

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Host,
            bindability: CommandBindability.Unbindable,
            description: $"Reads process working set/private bytes, uptime and managed heap generations in MiB, the bytes every thread has allocated so far (a reader diffs two reads), then the process account's live, reserved, cached, retirement and metadata bytes, budget/headroom, and the allocator's committed bytes now and at their peak and its reserved bytes as its own statistics count them (allocator-stats-*, a commit figure: mimalloc on Linux commits each arena whole as it reserves it and counts what it gave back with MADV_DONTNEED as committed still; the native-allocator row and allocator-arenas read the arenas' resident pages), the collector's committed bytes, the process's private bytes and its private resident bytes (process-private-resident, the private working set on Windows and resident anonymous and shared memory on Linux), what the process holds as its own (process-held: the private resident bytes and the resident paging-file sections it maps, which the host bar reads) and the commit of those sections (process-shared-commit), then measures the account (the allocator's committed bytes, the collector's and a page walk of the process, which also reads every sampled owner; the walk runs off the host loop and the line answers once it completes) and prints each pool by physical memory (host always; a discrete adapter's device memory, named absent on unified memory or without a device) with its physical total, budget, spend limit, the bytes it holds (held, their peak, and the part replaced objects still hold until their readers finish), the bytes it has promised, its room, what stands past the limit, the admissions made alone (a play read with no other promise standing, or finishing work in the authoring pool's progress slot), the most bytes authoring held past its slots at once (overrun) with the charges that went past (overrun-charges) and the authoring waits for a slot, the allocations admitted past the limit because their class cannot give way, the refusals (with refused-by: the owners refused most, each with the door that refused it, reserve for a reservation past the room, cache for a cache's charge past it, past-bar for storage that gives way past the authored bar), the device's own refusals and the trims pressure fired (in host memory the limit, held and promised bytes are play's, the authored bar's working set, followed by the private bytes beyond what the pool holds and play's part of them, the machine's limit on play and authoring together, the system's commit charge and commit limit (none where the system enforces no limit), whether authoring is apart or on the play bar as in a player's build, authoring's held, promised and room, and the authoring pool's budget, its free and carved slots by size class and the progress slot, and how many times it was carved), then its held and promised bytes by class (fixed, workspace, floors, support, elastic, caches), and its physical rows, which alone add: device-blocks (the ledgers' blocks placed in the pool), and in host memory, as resident bytes, native-allocator (the allocator's arenas' resident pages), native-direct (native storage outside the allocator, such as region host copies), managed, and runtime-and-driver (the walk's private resident bytes less its write-combined and uncached driver views, the private allocations holding a backend's mapped view and the other host rows), and mapped (the walk's resident mapped views no backend mapped), each with the bytes its owners name and its residual; then the sample's age, the collection the managed figure describes and the residuals sampling skew made negative, then the walk's private, driver-mapped (write-combined and uncached views of graphics allocations, which the device-blocks rows count), mapped and image bytes, each with the part in the working set, the mapped views by what they hold (a file, or a paging-file section mapped for graphics, as code or otherwise) with their locked and shared pages, the largest views, the mapped files by directory, and the allocations and views holding a view a backend mapped, by its family, the device memory reading the account last recorded (state, serial, whether estimated) and for each segment its API budget, usage and reservation figures beside the bytes the backend ledger placed in it, then each ledger segment's admission (its limit, the limit a device refusal left, and its held, peak and promised bytes; retired bytes are stated by their holders, which name a pool, so they read on the pool), then each ledger segment row with its held bytes, the part the owner families name and the residual, its peak, allocated and released bytes and placement disagreements, then the {FamilyRows} families holding most device memory (owner without its instance, then the part) per segment with their held, peak, allocated and released bytes and the rest summed, then the JIT's compiled-method count, IL bytes and compilation time so far; with an argument it takes the forms {HostMemoryForms.Spelling}. Reservations are future admission promises, not allocated bytes. owners reads one atomic charged/reserved-owner census (default 20 largest rows, 0 all), including categories, the rows each owner names, actual peaks, future promises and disposed owners whose storage is still held; omitted totals reconcile the displayed rows. names sums the same owners by name, pool and allowance (default 20 largest rows, 0 all), each with its owner count and the rows it names, so thousands of small owners of one name (published mesh payloads) read as one row; its header adds the account's live, reserved and cached bytes, the allocator's committed bytes now and at their peak and the host pool's held, peak and private-resident peak, alongside a walk of private driver mappings. Each census reports driver-nonresident in bytes beside private-resident-peak and private-commit-peak. families reads every device ledger's owner families (default 20 largest rows, 0 all), the census the plain reading cuts to its {FamilyRows} largest, each with what it held when its segment last stood at its peak (at-peak); peak lists the same rows most held at that peak first, which names who held the most the device ever held at once. Registered memory.* backend counters follow as separate observations, with aperture bytes already included in device-local bytes. collect trims cache claims, compacts the LOH and asks the native allocator to collect (under --debug-allocator, checking every quarantined block first); active consumers retain their storage, and deferred-trims counts cache trims still waiting for their owner thread (a residency services its own on its next frame), so a reading taken right after collect can still hold their storage. budget lowers a pool's budget or restores the derived one with auto: host memory when no pool is named, and device caps the pool at a figure where it is below the sum of the device segments' spend limits (a device profile's memory bar is such a cap); a lowered budget trims the caches, nothing held is released, an admission that gives way is refused past it, and the authoring pool reads it at its next carving.",
            forms: HostMemoryForms,
            handler: (context, args) => {
                if ((args.Count is 1 or 2) && args.Is(index: 0, value: "owners")) {
                    var limit = 20;

                    if ((args.Count == 2) && (!args.TryInt(index: 1, value: out limit) || (limit < 0))) {
                        return CommandResult.Error(output: "[host.memory: owners expects an optional nonnegative row limit; 0 lists all charged/reserved owners]");
                    }
                    return Answer<long?>(context, Puck.Hosting.HostMemory.DriverNonresidentBytes, driver => DescribeOwners(limit, driver));
                }
                if ((args.Count is 1 or 2) && args.Is(index: 0, value: "names")) {
                    var limit = 20;

                    if ((args.Count == 2) && (!args.TryInt(index: 1, value: out limit) || (limit < 0))) {
                        return CommandResult.Error(output: "[host.memory: names expects an optional nonnegative row limit; 0 lists every name]");
                    }
                    return Answer<long?>(context, Puck.Hosting.HostMemory.DriverNonresidentBytes, driver => DescribeOwnerNames(limit, driver));
                }
                if ((args.Count is 1 or 2) && (args.Is(index: 0, value: "families") || args.Is(index: 0, value: "peak"))) {
                    var limit = 20;

                    if ((args.Count == 2) && (!args.TryInt(index: 1, value: out limit) || (limit < 0))) {
                        return CommandResult.Error(output: "[host.memory: families and peak expect an optional nonnegative row limit; 0 lists every family]");
                    }
                    var atPeak = args.Is(index: 0, value: "peak");
                    return Answer<long?>(context, Puck.Hosting.HostMemory.DriverNonresidentBytes, driver => DescribeFamilies(limit, atPeak, driver));
                }
                if ((args.Count is 2 or 3) && args.Is(index: 0, value: "budget")) {
                    var pool = (((args.Count == 3) && args.Is(index: 1, value: "device")) ? PhysicalMemory.Device : PhysicalMemory.Host);
                    var value = (args.Count - 1);

                    if ((args.Count == 2) || args.Is(index: 1, value: "device") || args.Is(index: 1, value: "host")) {
                        if (args.Is(index: value, value: "auto")) { MemoryAccount.Shared.SetBudget(bytes: null, pool: pool); return Answer(context: context); }
                        if (long.TryParse(args[value], NumberStyles.None, CultureInfo.InvariantCulture, out var budget)) {
                            MemoryAccount.Shared.SetBudget(bytes: budget, pool: pool);
                            return Answer(context: context);
                        }
                    }
                }
                if (args.Count == 0) {
                    return Answer(context: context);
                }
                if ((args.Count == 1) && args.Is(index: 0, value: "collect")) {
                    MemoryAccount.Shared.TrimCaches();
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(
                        blocking: true,
                        compacting: true,
                        generation: GC.MaxGeneration,
                        mode: GCCollectionMode.Forced
                    );
                    (allocator as IAllocatorStatistics)?.Collect();

                    return Answer(context: context);
                }

                return HostMemoryForms.Refuse(args: in args);
            },
            name: "host.memory"
        );
    }
}
