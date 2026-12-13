using Puck.Abstractions.Memory;

namespace Puck.State;

/// <summary>
/// The byte account a state arena's native storage is charged to: its numeric columns, its journal's record and its
/// scratch's unmanaged leases, each taken from the process's allocator (<see cref="ProcessAllocator.Current"/>) and freed
/// with the arena (<see cref="StateArena.Dispose"/>) or once the collector finds it unreachable
/// (<see cref="NativeStorage"/>). A host sets the account once, before it builds an arena, as it installs the process's
/// allocator; storage built before then, or in a process that sets none (a test host), is unmetered.
/// </summary>
/// <remarks>Invariant: an arena's storage keeps the account it was built with, so a block is released to the account
/// that was charged for it however the setting changes afterwards. The account must admit what it is charged without
/// refusing (a play owner whose class cannot give way): an arena grows inside a write, and a write's outcome never
/// depends on the host's memory.</remarks>
public static class ArenaMemory {
    private static IAllocationObserver? AccountField;

    /// <summary>Gets or sets the account arenas built afterwards charge their native storage to, or
    /// <see langword="null"/> for unmetered storage.</summary>
    public static IAllocationObserver? Account {
        get => Volatile.Read(location: ref AccountField);
        set => Volatile.Write(location: ref AccountField, value: value);
    }

    // A new owner's storage: the process's allocator and the account as it stands now.
    internal static NativeStorage Storage() => new(allocator: null, observer: Account);
}
