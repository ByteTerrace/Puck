using Puck.Networking;

namespace Puck.World.Server;

/// <summary>What a named machine's lease held when it was captured.</summary>
public enum WorldMachineCheckpointKind : byte {
    /// <summary>The provider's runtime, whose image the row carries.</summary>
    Running = 0,
    /// <summary>A preparation refusal, which carries no runtime image and never advanced.</summary>
    Refused = 1,
    /// <summary>The provider's runtime holding no content (its declaration's content file was absent, or its
    /// configuration names none), which carries no runtime image and never advanced.</summary>
    Empty = 2,
}
/// <summary>One named machine's lease kind, opaque runtime image and world-owned generation bookkeeping.</summary>
/// <param name="Name">The declared machine name.</param>
/// <param name="Engine">The provider identity.</param>
/// <param name="Kind">Whether the machine ran, ran with no content, or was refused; a restore refuses a row whose kind
/// differs from the live lease's, except a row with no image over a lease that holds no progress.</param>
/// <param name="Generation">The instance generation used to reject stale operations.</param>
/// <param name="CompletedSteps">The host's synchronous step count; zero for a refused or empty machine.</param>
/// <param name="RuntimeState">The complete provider-owned checkpoint encoding; empty for a refused or empty
/// machine.</param>
/// <param name="ContentSelection">The library title the machine ran (<see cref="WorldMachine.ContentBy"/>), 0 for its
/// own content; a restore mounts it before the image, so the image restores onto the content it was taken from.</param>
[WireRecord]
public sealed partial record WorldMachineCheckpoint(
    [WireSent(Cap = WireLimits.MaxStringBytes), WireCheck(typeof(WireRecordSupport), nameof(WireRecordSupport.IsNonEmpty))] string Name,
    [WireSent(Cap = WireLimits.MaxStringBytes), WireCheck(typeof(WireRecordSupport), nameof(WireRecordSupport.IsNonEmpty))] string Engine,
    [WireSent] WorldMachineCheckpointKind Kind,
    [WireSent] ulong Generation,
    [WireSent] long CompletedSteps,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxSectionBytes)] byte[] RuntimeState,
    [WireSent] int ContentSelection = 0
) {
    /// <summary>Gets whether the row's image and step count fit its kind: a running row carries an image and a
    /// non-negative count, a refused or empty row neither.</summary>
    public bool IsWellFormed => (Kind switch {
        WorldMachineCheckpointKind.Running => ((CompletedSteps >= 0) && (RuntimeState is { Length: > 0 })),
        WorldMachineCheckpointKind.Refused or WorldMachineCheckpointKind.Empty => ((CompletedSteps == 0) && (RuntimeState is { Length: 0 })),
        _ => false,
    });
}
/// <summary>One declared screen's slot state the host owns beside its declaration: the magazine selector a screen
/// operation moves and the cable link the screen belongs to.</summary>
/// <param name="Index">The declared screen index.</param>
/// <param name="SelectedEntry">The 0-based magazine selector; zero for a screen with no magazine.</param>
/// <param name="LinkName">The cable link the screen belongs to, one of the checkpoint's links, or
/// <see langword="null"/> for none.</param>
[WireRecord]
public sealed partial record WorldMachineSlotCheckpoint([WireSent] int Index, [WireSent] int SelectedEntry, [WireSent(Cap = WireLimits.MaxStringBytes)] string? LinkName);
/// <summary>One cable link row the host holds: its name, member screens in cable order, whether the document declares
/// it, and why it is dormant. A live coupled link refuses capture, so every captured link is dormant.</summary>
/// <param name="Name">The link's stable name.</param>
/// <param name="Members">The member screen indices in cable order.</param>
/// <param name="Declared">Whether the document's machine sources declare the link.</param>
/// <param name="DormantReason">Why the link established no coupled transport, or <see langword="null"/> when its
/// members had no machine to couple.</param>
[WireRecord]
public sealed partial record WorldMachineLinkCheckpoint(
    [WireSent(Cap = WireLimits.MaxStringBytes), WireCheck(typeof(WireRecordSupport), nameof(WireRecordSupport.IsNonEmpty))] string Name,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxAuthoredRows)] IReadOnlyList<int> Members,
    [WireSent] bool Declared,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? DormantReason
);
/// <summary>Durable state owned by a world's machine host, captured at an authoritative world boundary.</summary>
/// <param name="Revision">The machine inventory revision.</param>
/// <param name="NextGeneration">The next generation available to a replacement machine.</param>
/// <param name="AnyEverPumped">Whether this host has advanced any machine.</param>
/// <param name="Instances">The complete named runtime inventory.</param>
/// <param name="Slots">Every declared screen's slot state, in index order.</param>
/// <param name="Links">Every cable link row, in name order.</param>
[WireRecord(Check = nameof(CheckBookkeeping))]
public sealed partial record WorldMachineHostCheckpoint(
    [WireSent] ulong Revision,
    [WireSent] ulong NextGeneration,
    [WireSent] bool AnyEverPumped,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxAuthoredRows)] IReadOnlyList<WorldMachineCheckpoint> Instances,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxAuthoredRows)] IReadOnlyList<WorldMachineSlotCheckpoint> Slots,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxAuthoredRows)] IReadOnlyList<WorldMachineLinkCheckpoint> Links
) {
    // Refuses an inventory whose generations or names collide or run past the next generation, and slots or links
    // that do not form one consistent cable map.
    private static void CheckBookkeeping(ref WireReader reader, in WorldMachineHostCheckpoint host) {
        var next = host.NextGeneration;
        var instances = host.Instances;
        var slots = host.Slots;
        var links = host.Links;

        if ((next == 0) ||
            instances.Any(predicate: row => ((row.Generation == 0) || (row.Generation >= next) || !row.IsWellFormed)) ||
            (instances.Select(selector: static row => row.Name).Distinct(comparer: StringComparer.Ordinal).Count() != instances.Count) ||
            (instances.Select(selector: static row => row.Generation).Distinct().Count() != instances.Count)) {
            reader.Fail(detail: "machine section has invalid inventory or generation bookkeeping", refusal: WireRefusal.PayloadMalformed);
            return;
        }
        if (slots.Any(predicate: static row => ((row.Index < 0) || (row.SelectedEntry < 0))) ||
            (slots.Select(selector: static row => row.Index).Distinct().Count() != slots.Count) ||
            (links.Select(selector: static row => row.Name).Distinct(comparer: StringComparer.Ordinal).Count() != links.Count) ||
            links.Any(predicate: static row => ((row.Members.Count < 2) || row.Members.Any(predicate: static member => (member < 0)) || (row.Members.Distinct().Count() != row.Members.Count))) ||
            slots.Any(predicate: row => ((row.LinkName is { } name) && !links.Any(predicate: link => (string.Equals(a: link.Name, b: name, comparisonType: StringComparison.Ordinal) && link.Members.Contains(value: row.Index)))))) {
            reader.Fail(detail: "machine section has invalid screen slots or links", refusal: WireRefusal.PayloadMalformed);
        }
    }

    /// <summary>An empty machine inventory for compositions without a machine host.</summary>
    public static WorldMachineHostCheckpoint Empty { get; } = new(
        AnyEverPumped: false,
        Instances: [],
        Links: [],
        NextGeneration: 1,
        Revision: 0,
        Slots: []
    );
}
/// <summary>Optional complete-state persistence for a world machine host. Unsupported live state refuses capture;
/// a failed restore requires disposal of the private, newly created host.</summary>
public interface IWorldMachineCheckpointHost {
    /// <summary>Captures each runtime after all its accepted steps have completed, with every screen slot's selector
    /// and link membership and every link row.</summary>
    /// <returns>The complete machine inventory, its runtime images, slots and links.</returns>
    /// <exception cref="InvalidOperationException">A machine has no durable checkpoint capability, or a link couples
    /// its members live.</exception>
    WorldMachineHostCheckpoint CaptureCheckpoint();
    /// <summary>Restores exactly the declared machine inventory, slots and links: before its first simulation step,
    /// for a restored activation, or over running machines, for a history seek or a replay drive rewinding them. Each
    /// runtime restores behind the steps it already accepted, so a rewind never races one still in flight; every link
    /// the host holds is torn down and the checkpoint's rows take their place. The restore applies completely or
    /// changes nothing: every row, slot and link, and every runtime image, is checked before anything is applied.</summary>
    /// <param name="checkpoint">The captured host and runtime state.</param>
    /// <exception cref="InvalidDataException">The checkpoint's inventory, kinds, runtime images, slots or links do not
    /// fit this host's declared machines and screens; nothing was applied.</exception>
    void RestoreCheckpoint(WorldMachineHostCheckpoint checkpoint);
    /// <summary>Checks a checkpoint against the machines and screens a prepared, not yet committed, plan would leave
    /// the host with, through the checks <see cref="RestoreCheckpoint"/> runs before it applies anything. A caller that
    /// must move a configuration before restoring over it validates here first, so a checkpoint the restored host
    /// would refuse leaves the live host unmoved.</summary>
    /// <param name="checkpoint">The captured host and runtime state.</param>
    /// <param name="plan">The plan this host prepared for the configuration the restore will run under.</param>
    /// <exception cref="InvalidDataException">The checkpoint does not fit the plan's machines and screens.</exception>
    /// <exception cref="InvalidOperationException">The host holds a link that couples its members live.</exception>
    /// <exception cref="ArgumentException"><paramref name="plan"/> is not a plan this host prepared.</exception>
    void ValidateCheckpoint(WorldMachineHostCheckpoint checkpoint, IWorldMachinePreparedPlan plan);
}
