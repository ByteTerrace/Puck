using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;

namespace Puck.World.Server;

/// <summary>Charges every live server's search jobs to the process memory account as the managed owner
/// <c>state.search</c>, so <c>host.memory</c> reads what the jobs hold resident beside every other owner.</summary>
/// <remarks>A search is held weakly: a server that ends, or a search an arena change replaced, leaves the census once
/// it is collected, with no teardown to call. The frame thread samples the jobs' resident bytes under the
/// census lock. <see cref="ArenaSearch.ResidentBytes"/> reads the installed job arrays from any thread.</remarks>
internal static class WorldSearchMemory {
    private static readonly Lock Gate = new();
    private static readonly List<WeakReference<ArenaSearch>> Searches = [];
    private static readonly Lazy<IDisposable> Owner = new(valueFactory: static () => MemoryAccount.Shared.CreateSampledOwner(
        backing: MemoryBacking.Managed,
        name: "state.search",
        read: Read
    ));

    /// <summary>Adds a search to the census.</summary>
    /// <param name="search">The search a server steps.</param>
    public static void Track(ArenaSearch search) {
        _ = Owner.Value;
        lock (Gate) {
            WeakReference<ArenaSearch>? vacant = null;
            foreach (var entry in Searches) {
                if (!entry.TryGetTarget(out var current)) { vacant = entry; }
                else if (ReferenceEquals(current, search)) { return; }
            }
            if (vacant is null) { Searches.Add(new WeakReference<ArenaSearch>(search)); }
            else { vacant.SetTarget(search); }
        }
    }

    private static long Read() {
        var total = 0L;

        lock (Gate) {
            for (var index = Searches.Count - 1; index >= 0; index--) {
                if (Searches[index].TryGetTarget(out var search)) {
                    total += search.ResidentBytes;
                } else {
                    Searches[index] = Searches[^1];
                    Searches.RemoveAt(Searches.Count - 1);
                }
            }
        }

        return total;
    }
}
