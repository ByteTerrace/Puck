using System.Runtime.CompilerServices;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;

namespace Puck.World.Server;

/// <summary>Charges every live server's search jobs to the process memory account as the managed owner
/// <c>state.search</c>, so <c>host.memory</c> reads what the jobs hold resident beside every other owner.</summary>
/// <remarks>A search is held weakly: a server that ends, or a search an arena change replaced, leaves the census once
/// it is collected, with no teardown to call. The account samples the census off the host loop, which
/// <see cref="ArenaSearch.ResidentBytes"/> allows.</remarks>
internal static class WorldSearchMemory {
    [SideTable(reason: "a census of the live searches by reference, holding no value derived from them")]
    private static readonly ConditionalWeakTable<ArenaSearch, object?> Searches = [];
    private static readonly Lazy<IDisposable> Owner = new(valueFactory: static () => MemoryAccount.Shared.CreateSampledOwner(
        backing: MemoryBacking.Managed,
        name: "state.search",
        read: Read
    ));

    /// <summary>Adds a search to the census.</summary>
    /// <param name="search">The search a server steps.</param>
    public static void Track(ArenaSearch search) {
        _ = Owner.Value;
        Searches.AddOrUpdate(key: search, value: null);
    }

    private static long Read() {
        var total = 0L;

        foreach (var (search, _) in Searches) {
            total += search.ResidentBytes;
        }

        return total;
    }
}
