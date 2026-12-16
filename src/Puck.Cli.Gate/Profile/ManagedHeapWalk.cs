using System.Diagnostics.Tracing;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using Puck.Abstractions;
using Puck.Hosting;

namespace Puck.Cli.Profile;

/// <summary>
/// A suspended walk of another .NET process's managed heap: the runtime's own heap dump, the technique <c>dotnet-gcdump</c>
/// uses. An EventPipe session this process opens on the target through its diagnostics port enables the runtime provider's
/// heap-collect and heap-dump keywords, which make the runtime run one blocking full collection with every managed
/// thread suspended and, during it, write each live object (its address, size, type and the objects it refers to) and
/// each root to the event stream. The walk reads the stream back and names the large object heap's tenants: each object
/// of at least the large object threshold (85,000 bytes) counts in the totals, and each group of at least a stated size is
/// named by its type and the first holder found (the type of an object referring to it, or the kind of root that keeps
/// it), grouped by both. The collection compacts nothing it would not otherwise, and its pause is the walk's suspension;
/// reading the stream takes seconds on a heap of a few gigabytes. The walk runs in the reading process, so the target
/// pays only the collection, and no engine process carries the trace-parsing package.
/// </summary>
public static class ManagedHeapWalk {
    /// <summary>The runtime's large object threshold, in bytes: an object at least this large is allocated on the large
    /// object heap (the default of <c>GCLOHThreshold</c>, which Puck does not set).</summary>
    public const long LargeObjectBytes = 85_000;

    private const string RuntimeProvider = "Microsoft-Windows-DotNETRuntime";
    // The most referrers a small-object group's chain names; its links mark a root or an unreached end with these
    // values, which no type id takes.
    private const int SmallDepth = 3;
    private const ulong RootLink = ulong.MaxValue;
    private const ulong UnreachedLink = (ulong.MaxValue - 1UL);

    /// <summary>Walks a process's heap.</summary>
    /// <param name="processId">The target process, which must expose its diagnostics port (the default of every .NET
    /// process) to this user.</param>
    /// <param name="minimumBytes">The smallest tenant group to name. Smaller groups count only in the
    /// totals.</param>
    /// <param name="depth">How many first referrers to name above each tenant's objects, at least one: the holder, the
    /// holder's holder, and so on.</param>
    /// <param name="pathType">The full name of a type whose every live object is traced back to the root that keeps it
    /// (<see cref="HeapWalk.Paths"/>), or <see langword="null"/> to trace none.</param>
    /// <returns>The walk.</returns>
    /// <exception cref="InvalidOperationException">The runtime wrote no heap dump.</exception>
    /// <exception cref="ServerNotAvailableException">The process exposes no diagnostics port.</exception>
    public static HeapWalk Run(int processId, long minimumBytes, int depth = 1, string? pathType = null) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: depth, other: 1);
        var keywords = (long)(ClrTraceEventParser.Keywords.GC | ClrTraceEventParser.Keywords.GCHeapSurvivalAndMovement | ClrTraceEventParser.Keywords.GCHeapCollect | ClrTraceEventParser.Keywords.GCHeapDump | ClrTraceEventParser.Keywords.GCHeapAndTypeNames | ClrTraceEventParser.Keywords.Type);
        var started = ProcessInspection.StartTicks(processId);
        var client = new DiagnosticsClient(processId: processId);
        using var session = client.StartEventPipeSession(providers: [new EventPipeProvider(eventLevel: EventLevel.Verbose, keywords: keywords, name: RuntimeProvider)], requestRundown: false, circularBufferMB: 1024);
        using var source = new EventPipeEventSource(stream: session.EventStream);

        var types = new Dictionary<ulong, string>();
        // Every node in the order the dump wrote it, with the index of its first edge; edges follow their nodes in order.
        var nodes = new List<(ulong Address, ulong Size, ulong Type, int FirstEdge, int Edges)>();
        var edges = new List<ulong>();
        var roots = new Dictionary<ulong, string>();
        var dependents = new List<(ulong Key, ulong Value)>();
        var dumpCollection = -1;
        var done = false;
        long? largeHeapBytes = null;
        long? committed = null;
        var ranges = new List<(ulong Start, ulong Length)>();
        int? measuringRuntime = null;

        // HeapStats carries a runtime ID but no collection number. Take the dump's own
        // generation sizes while its blocking collection is the latest in that runtime.
        // Stats can follow GCStop in the buffered events that drain as we stop.
        source.Clr.GCStart += data => {
            if ((dumpCollection < 0) && (data.Depth == 2) && (data.Reason == GCReason.Induced)) {
                dumpCollection = data.Count;
                measuringRuntime = data.ClrInstanceID;
            } else if (data.ClrInstanceID == measuringRuntime) {
                measuringRuntime = null;
            }
        };
        source.Clr.GCHeapStats += data => {
            if (data.ClrInstanceID == measuringRuntime) { largeHeapBytes ??= data.GenerationSize3; }
        };
        // The runtime reports generation ranges both before and after the collection.
        // The dump's object walk separates the two reports. Only the latter describes
        // the surviving segments. Reserved length alone does not tell us commitment.
        source.Clr.GCGenerationRange += data => {
            if (nodes.Count != 0 && !done && data.ClrInstanceID == measuringRuntime && data.Generation == 3) {
                ranges.Add((data.RangeStart, data.RangeReservedLength));
            }
        };
        source.Clr.GCStop += data => {
            if (!done && (data.Count == dumpCollection)) {
                done = true;
                if (OperatingSystem.IsWindows()) { committed = LargeHeapCommit.Read(processId, ranges); }
                // Stopping from the reading thread would wait on itself; the stream ends once the session stops.
                _ = Task.Run(action: session.Stop);
            }
        };
        source.Clr.TypeBulkType += data => {
            for (var index = 0; (index < data.Count); index++) {
                var type = data.Values(index: index);

                var name = type.TypeName;
                if (!string.IsNullOrWhiteSpace(name) && name != "?") { types[type.TypeID] = name; }
            }
        };
        source.Clr.GCBulkNode += data => {
            for (var index = 0; (index < data.Count); index++) {
                var node = data.Values(index: index);
                var first = (nodes.Count == 0) ? 0 : (nodes[^1].FirstEdge + nodes[^1].Edges);

                nodes.Add(item: (node.Address, node.Size, node.TypeID, first, checked((int)node.EdgeCount)));
            }
        };
        source.Clr.GCBulkEdge += data => {
            for (var index = 0; (index < data.Count); index++) { edges.Add(item: data.Values(index: index).Target); }
        };
        source.Clr.GCBulkRootEdge += data => {
            for (var index = 0; (index < data.Count); index++) {
                var root = data.Values(index: index);

                // A weak handle keeps nothing alive: naming it a root would end a retention path at the weak
                // reference that observes an object instead of the strong path that keeps it.
                if ((root.GCRootFlag & GCRootFlags.WeakRef) != 0) { continue; }
                _ = roots.TryAdd(key: root.RootedNodeAddress, value: $"root:{root.GCRootKind}");
            }
        };
        // A conditional weak table's entry keeps its value alive exactly while its key is reachable; the dump writes the
        // pair apart from both objects' own edges.
        source.Clr.GCBulkRootConditionalWeakTableElementEdge += data => {
            for (var index = 0; (index < data.Count); index++) {
                var entry = data.Values(index: index);

                dependents.Add(item: (entry.GCKeyNodeID, entry.GCValueNodeID));
            }
        };
        source.Process();

        if (!done) { throw new InvalidOperationException(message: "The runtime wrote no heap dump: the session ended before its collection finished."); }

        // The two bulk streams are positional. A missing buffer would shift every subsequent referrer.
        if (source.EventsLost != 0 || (nodes.Count > 0 && nodes[^1].FirstEdge + nodes[^1].Edges != edges.Count)) {
            throw new InvalidOperationException("The runtime heap dump lost events or edges. The holder graph is incomplete.");
        }

        var index = new Dictionary<ulong, int>(capacity: nodes.Count);
        var liveTypes = new HashSet<ulong>();
        for (var at = 0; at < nodes.Count; at++) {
            index.TryAdd(nodes[at].Address, at);
            liveTypes.Add(nodes[at].Type);
        }
        var reused = 0;
        try {
            if (ProcessInspection.StartTicks(processId) == started) {
                reused = ProcessTypeNames.Complete(PuckUserDirectory.Resolve("heap-types", requireUserProfile: true), processId, started, liveTypes, types);
            }
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {
            // A process that exited after its collection can still be reported from the dump.
        }
        liveTypes.ExceptWith(types.Keys);

        // A stack byref or a pin may name an interior address. Resolve only unmatched roots, in one pass
        // over the heap, using object extents so a gap can never be attributed to the previous object.
        var interiors = roots.Keys.Where(address => !index.ContainsKey(address)).Order().ToArray();
        if (interiors.Length != 0) {
            foreach (var node in nodes) {
                var start = Array.BinarySearch(interiors, node.Address);
                if (start < 0) { start = ~start; }
                if (start < interiors.Length && interiors[start] - node.Address < node.Size) {
                    roots.TryAdd(node.Address, roots[interiors[start]]);
                }
            }
        }

        // Use the same incoming edges for both heaps. A dependent handle is recorded outside the regular
        // edge stream. The live key keeps its value, just as in the path walk below.
        var firstReferrer = new int[nodes.Count];
        Array.Fill(firstReferrer, -1);
        for (var at = 0; at < nodes.Count; at++) {
            var node = nodes[at];
            for (var edge = node.FirstEdge; edge < node.FirstEdge + node.Edges; edge++) {
                if (index.TryGetValue(edges[edge], out var target) && firstReferrer[target] < 0 && target != at) { firstReferrer[target] = at; }
            }
        }
        foreach (var (key, value) in dependents) {
            if (index.TryGetValue(value, out var target) && firstReferrer[target] < 0 && index.TryGetValue(key, out var holder) && holder != target) {
                firstReferrer[target] = holder;
            }
        }

        long objects = 0, bytes = 0;
        var large = new Dictionary<(string Type, string Holder), (int Objects, long Bytes, long Largest)>();
        var holders = new List<string>();
        long liveBytes = 0, smallBytes = 0;
        var links = Math.Min(val1: depth, val2: SmallDepth);
        var small = new Dictionary<(ulong Type, ulong First, ulong Second, ulong Third), (int Objects, long Bytes)>();
        Span<ulong> chain = stackalloc ulong[SmallDepth];

        for (var at = 0; (at < nodes.Count); at++) {
            var node = nodes[at];

            liveBytes += ((long)node.Size);
            if (((long)node.Size) >= LargeObjectBytes) {
                objects++;
                var size = (long)node.Size;
                bytes += size;
                holders.Clear();
                var current = at;
                for (var level = 0; level < depth; level++) {
                    var parent = firstReferrer[current];
                    if (parent < 0) {
                        holders.Add(roots.GetValueOrDefault(nodes[current].Address, "unreached"));
                        break;
                    }
                    holders.Add(TypeName(nodes[parent].Type));
                    current = parent;
                }
                var tenant = (TypeName(node.Type), string.Join(" <- ", holders));
                var previous = large.GetValueOrDefault(tenant);
                large[tenant] = (previous.Objects + 1, previous.Bytes + size, Math.Max(previous.Largest, size));
                continue;
            }
            smallBytes += ((long)node.Size);
            chain.Clear();

            var cursor = at;

            for (var link = 0; (link < links); link++) {
                var next = firstReferrer[cursor];

                if (next < 0) {
                    chain[link] = (roots.ContainsKey(key: nodes[cursor].Address) ? RootLink : UnreachedLink);
                    break;
                }
                chain[link] = nodes[next].Type;
                cursor = next;
            }

            var key = (node.Type, chain[0], chain[1], chain[2]);

            small[key] = (small.TryGetValue(key: key, value: out var sum) ? ((sum.Objects + 1), (sum.Bytes + ((long)node.Size))) : (1, ((long)node.Size)));
        }

        string TypeName(ulong type) => types.TryGetValue(type, out var name) && !string.IsNullOrWhiteSpace(name) ? name : $"type-0x{type:x}";
        string LinkName(ulong link) => link switch { RootLink => "root", UnreachedLink => "unreached", _ => TypeName(type: link) };
        string ChainName((ulong Type, ulong First, ulong Second, ulong Third) key) =>
            string.Join(separator: " <- ", values: new[] { key.First, key.Second, key.Third }.TakeWhile(predicate: static link => (link != 0UL)).Select(selector: LinkName));

        var tenants = large
            .Where(entry => entry.Value.Bytes >= minimumBytes)
            .Select(entry => new HeapTenant(entry.Key.Type, entry.Key.Holder, entry.Value.Objects, entry.Value.Bytes) { Largest = entry.Value.Largest })
            .OrderByDescending(static tenant => tenant.Bytes)
            .ThenBy(static tenant => tenant.Type, StringComparer.Ordinal)
            .ThenBy(static tenant => tenant.Holder, StringComparer.Ordinal)
            .ToArray();

        var smallTenants = small
            .Where(predicate: entry => (entry.Value.Bytes >= minimumBytes))
            .Select(selector: entry => new HeapTenant(
                Bytes: entry.Value.Bytes,
                Holder: ChainName(key: entry.Key),
                Objects: entry.Value.Objects,
                Type: TypeName(type: entry.Key.Type)
            ))
            .OrderByDescending(keySelector: static tenant => tenant.Bytes)
            .ThenBy(keySelector: static tenant => tenant.Type, comparer: StringComparer.Ordinal)
            .ThenBy(keySelector: static tenant => tenant.Holder, comparer: StringComparer.Ordinal)
            .ToArray();

        var paths = ((pathType is null) ? [] : RetentionPaths(dependents: dependents, edges: edges, index: index, nodes: nodes, pathType: pathType, roots: roots, typeName: TypeName));

        return new(Bytes: bytes, Collection: dumpCollection, Nodes: nodes.Count, Objects: objects, Tenants: tenants) { ReusedTypes = reused, UnresolvedTypes = liveTypes.Count, LargeHeapBytes = largeHeapBytes, LargeHeapCommittedBytes = committed, LiveBytes = liveBytes, Paths = paths, SmallBytes = smallBytes, SmallTenants = smallTenants };
    }

    // Each live object of the named type traced to the root that keeps it. One breadth-first pass from every root over
    // the dump's edges gives each object a referrer on one of its shortest paths from a root, so the chain read back
    // from an object is a real retention path, not merely its first referrer: the link a first-referrer chain cannot
    // reach when an object graph refers to itself all the way up. Objects whose chains name the same types are counted
    // together; an object no root the dump named reaches reads as unreached. A conditional weak table's value is reached
    // from its key, as the collector reaches it, so its chain names the key that keeps it.
    private static HeapPath[] RetentionPaths(List<(ulong Address, ulong Size, ulong Type, int FirstEdge, int Edges)> nodes, List<ulong> edges, Dictionary<ulong, int> index, Dictionary<ulong, string> roots, List<(ulong Key, ulong Value)> dependents, string pathType, Func<ulong, string> typeName) {
        const int Unvisited = -2;
        const int Root = -1;
        var parent = new int[nodes.Count];
        var queue = new int[nodes.Count];
        var head = 0;
        var tail = 0;
        var valuesOf = new Dictionary<int, List<int>>();

        foreach (var (key, value) in dependents) {
            if (index.TryGetValue(key: key, value: out var keyAt) && index.TryGetValue(key: value, value: out var valueAt)) {
                if (!valuesOf.TryGetValue(key: keyAt, value: out var values)) { valuesOf[keyAt] = values = []; }
                values.Add(item: valueAt);
            }
        }
        Array.Fill(array: parent, value: Unvisited);
        foreach (var address in roots.Keys) {
            if (index.TryGetValue(key: address, value: out var at) && (parent[at] == Unvisited)) {
                parent[at] = Root;
                queue[tail++] = at;
            }
        }
        while (head < tail) {
            var at = queue[head++];
            var node = nodes[at];

            for (var edge = node.FirstEdge; (edge < Math.Min(val1: (node.FirstEdge + node.Edges), val2: edges.Count)); edge++) {
                if (index.TryGetValue(key: edges[edge], value: out var target) && (parent[target] == Unvisited)) {
                    parent[target] = at;
                    queue[tail++] = target;
                }
            }
            if (valuesOf.TryGetValue(key: at, value: out var held)) {
                foreach (var target in held) {
                    if (parent[target] == Unvisited) {
                        parent[target] = at;
                        queue[tail++] = target;
                    }
                }
            }
        }

        var chains = new Dictionary<string, (int Objects, int Links)>(comparer: StringComparer.Ordinal);
        var links = new List<string>();

        for (var at = 0; (at < nodes.Count); at++) {
            if (!string.Equals(a: typeName(arg: nodes[at].Type), b: pathType, comparisonType: StringComparison.Ordinal)) { continue; }
            links.Clear();
            links.Add(item: pathType);

            var cursor = at;

            while (parent[cursor] >= 0) {
                cursor = parent[cursor];
                links.Add(item: typeName(arg: nodes[cursor].Type));
            }
            links.Add(item: ((parent[cursor] == Root) ? roots[nodes[cursor].Address] : "unreached"));
            links.Reverse();

            var chain = string.Join(separator: " -> ", values: links);

            chains[chain] = (chains.TryGetValue(key: chain, value: out var held) ? ((held.Objects + 1), held.Links) : (1, links.Count));
        }

        return [.. chains
            .Select(selector: static entry => new HeapPath(Chain: entry.Key, Links: entry.Value.Links, Objects: entry.Value.Objects))
            .OrderBy(keySelector: static path => path.Links)
            .ThenBy(keySelector: static path => path.Chain, comparer: StringComparer.Ordinal)];
    }
}
/// <summary>The large objects as one heap dump saw them, in bytes.</summary>
/// <param name="Objects">The live objects of at least <see cref="ManagedHeapWalk.LargeObjectBytes"/>.</param>
/// <param name="Bytes">Their bytes.</param>
/// <param name="Nodes">The live objects the dump wrote, of every size.</param>
/// <param name="Collection">The index of the collection that wrote the dump.</param>
/// <param name="Tenants">The tenants of objects at least the walk's minimum size, largest first.</param>
public sealed record HeapWalk(long Objects, long Bytes, int Nodes, int Collection, IReadOnlyList<HeapTenant> Tenants) {
    /// <summary>Live types named from a previous walk of this process.</summary>
    public int ReusedTypes { get; init; }
    /// <summary>Distinct live type IDs with no known name after all lookups.</summary>
    public int UnresolvedTypes { get; init; }
    /// <summary>Gets the runtime's LOH size after the dump collection, including space between
    /// live objects, or null if the runtime did not report that collection's heap statistics.</summary>
    public long? LargeHeapBytes { get; init; }
    /// <summary>Gets Windows committed bytes in the post-collection LOH ranges at the walk,
    /// or null if the range or operating system reading is unavailable.</summary>
    public long? LargeHeapCommittedBytes { get; init; }
    /// <summary>Gets the bytes of every live object the dump wrote, large and small.</summary>
    public long LiveBytes { get; init; }
    /// <summary>Gets the bytes of the live objects under <see cref="ManagedHeapWalk.LargeObjectBytes"/>.</summary>
    public long SmallBytes { get; init; }
    /// <summary>Gets the small objects summed by type and chain of first referrers to the walk's depth, at most three (each
    /// link a referrer's type, or <c>root</c> or <c>unreached</c> where the chain ends), each group of at least the walk's
    /// minimum size, largest first.</summary>
    public IReadOnlyList<HeapTenant> SmallTenants { get; init; } = [];
    /// <summary>Gets each retention path the walk traced its path type's objects along, root first, shortest first; empty
    /// when it traced none.</summary>
    public IReadOnlyList<HeapPath> Paths { get; init; } = [];
}
/// <summary>The objects of one type one retention path keeps.</summary>
/// <param name="Chain">The path from the root kind through each referrer's type to the objects' own type, joined by
/// <c> -> </c>; it starts with <c>unreached</c> when no root reaches them.</param>
/// <param name="Links">The links the chain names, its root included.</param>
/// <param name="Objects">The objects whose shortest path from a root names these types.</param>
public sealed record HeapPath(string Chain, int Links, int Objects);
/// <summary>One tenant of the large object heap: the objects of one type one holder keeps.</summary>
/// <param name="Type">The objects' type.</param>
/// <param name="Holder">The first holder the walk found: the type of an object referring to them, a <c>root:</c> kind,
/// or <c>unreached</c>.</param>
/// <param name="Objects">The objects.</param>
/// <param name="Bytes">Their bytes.</param>
public sealed record HeapTenant(string Type, string Holder, int Objects, long Bytes) {
    /// <summary>Gets the largest object's bytes.</summary>
    public long Largest { get; init; }
}
