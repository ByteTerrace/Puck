namespace Puck.Cli.Analysis;

/// <summary>State of one type that the same members use together.</summary>
/// <param name="State">The names of the state in it.</param>
/// <param name="Members">The members that use this state and no other group's.</param>
/// <param name="Bridges">The members that use this state and another group's, most of this group's state first.</param>
/// <param name="Leaks">The share of this group's use that lies in <paramref name="Bridges"/>, from 0 to 1.</param>
/// <param name="Needs">The shared state its members use, which a type made of this group would have to be given.</param>
/// <param name="CallsOut">The members outside the group that its members call.</param>
/// <param name="CalledBy">The members outside the group that call its members.</param>
/// <param name="ReadBy">The other types, nested ones included, that use its state directly and not through a member.</param>
internal sealed record AnatomyGroup(
    IReadOnlyList<string> State,
    IReadOnlyList<AnatomyMember> Members,
    IReadOnlyList<AnatomyMember> Bridges,
    double Leaks,
    IReadOnlyList<string> Needs,
    IReadOnlyList<string> CallsOut,
    IReadOnlyList<string> CalledBy,
    IReadOnlyList<string> ReadBy
) {
    /// <summary>Gets the lines of the members that use only this group.</summary>
    public int Lines => Members.Sum(selector: static member => member.Lines);
    /// <summary>Gets the number of places a type made of this group would still be tied to what it left: the members that
    /// use both, the shared state it needs, the members outside that it calls and the types that use its state directly.
    /// </summary>
    public int Ties => (Bridges.Count + Needs.Count + CallsOut.Count + ReadBy.Count);
}

/// <summary>The state of a type, parted by which members use it together.</summary>
/// <param name="Groups">The groups, the ones that stand most apart first.</param>
/// <param name="Shared">The state so many members use that it belongs to no group.</param>
/// <param name="Unused">The state no member outside construction uses.</param>
internal sealed record AnatomyGroups(IReadOnlyList<AnatomyGroup> Groups, IReadOnlyList<string> Shared, IReadOnlyList<string> Unused) {
    // State that more than this share of the members uses ties everything to everything and says nothing about groups.
    private const double SharedShare = 0.12;
    private const int SharedLeast = 12;

    // Each member binds the state it uses, the more weakly the more it uses: a member that touches forty fields says
    // little about any two of them.
    private static double[][] Bind(List<AnatomyMember> members, Dictionary<string, int> ordinals) {
        var weights = new double[ordinals.Count][];

        for (var row = 0; (row < weights.Length); row++) { weights[row] = new double[ordinals.Count]; }
        foreach (var member in members) {
            var used = member.Touches.Keys.Where(predicate: ordinals.ContainsKey).Select(selector: name => ordinals[name]).ToArray();

            if (used.Length < 2) { continue; }

            var share = (1d / (used.Length - 1));

            foreach (var left in used) {
                foreach (var right in used) {
                    if (left != right) { weights[left][right] += share; }
                }
            }
        }

        return weights;
    }
    // Louvain's two steps, repeated: move each node to the neighbouring community that raises modularity most, then make
    // each community one node. Nodes are visited in order, so one type always parts the same way.
    private static int[] Part(double[][] weights) {
        var count = weights.Length;
        var membership = Enumerable.Range(count: count, start: 0).ToArray();
        var graph = weights;

        while (true) {
            var size = graph.Length;
            var degree = graph.Select(selector: static row => row.Sum()).ToArray();
            var total = degree.Sum();

            if (total <= 0d) { return membership; }

            var community = Enumerable.Range(count: size, start: 0).ToArray();
            var mass = ((double[])degree.Clone());
            var moved = false;

            for (var pass = 0; (pass < 64); pass++) {
                var changed = false;

                for (var node = 0; (node < size); node++) {
                    var home = community[node];
                    var ties = new Dictionary<int, double>();

                    for (var other = 0; (other < size); other++) {
                        if ((other != node) && (graph[node][other] > 0d)) { ties[community[other]] = (ties.GetValueOrDefault(key: community[other]) + graph[node][other]); }
                    }

                    mass[home] -= degree[node];

                    var best = home;
                    var gain = (ties.GetValueOrDefault(key: home) - ((mass[home] * degree[node]) / total));

                    foreach (var (candidate, tie) in ties.OrderBy(keySelector: static pair => pair.Key)) {
                        var value = (tie - ((mass[candidate] * degree[node]) / total));

                        if (value > (gain + 1e-9)) { (best, gain) = (candidate, value); }
                    }

                    mass[best] += degree[node];
                    if (best != home) { (community[node], changed, moved) = (best, true, true); }
                }

                if (!changed) { break; }
            }

            if (!moved) { return membership; }

            var names = community.Distinct().Order().Select(selector: static (value, position) => (value, position)).ToDictionary(elementSelector: static pair => pair.position, keySelector: static pair => pair.value);
            var merged = new double[names.Count][];

            for (var row = 0; (row < merged.Length); row++) { merged[row] = new double[names.Count]; }
            for (var left = 0; (left < size); left++) {
                for (var right = 0; (right < size); right++) { merged[names[community[left]]][names[community[right]]] += graph[left][right]; }
            }
            for (var node = 0; (node < count); node++) { membership[node] = names[community[membership[node]]]; }

            graph = merged;
        }
    }

    /// <summary>Parts a type's state into groups.</summary>
    public static AnatomyGroups Of(AnatomyType type) {
        var working = type.Members.Where(predicate: static member => !member.Construction).ToList();
        var uses = type.State.Select(selector: static state => state.Name).Distinct(comparer: StringComparer.Ordinal).ToDictionary(
            comparer: StringComparer.Ordinal,
            elementSelector: name => working.Count(predicate: member => member.Touches.ContainsKey(key: name)),
            keySelector: static name => name
        );
        var limit = Math.Max(val1: SharedLeast, val2: ((int)(working.Count(predicate: static member => (member.Touches.Count > 0)) * SharedShare)));
        var shared = uses.Where(predicate: pair => (pair.Value > limit)).OrderByDescending(keySelector: static pair => pair.Value).Select(selector: static pair => pair.Key).ToList();
        var unused = uses.Where(predicate: static pair => (pair.Value == 0)).Select(selector: static pair => pair.Key).Order(comparer: StringComparer.Ordinal).ToList();
        var names = uses.Where(predicate: pair => ((pair.Value > 0) && (pair.Value <= limit))).Select(selector: static pair => pair.Key).Order(comparer: StringComparer.Ordinal).ToList();
        var ordinals = names.Select(selector: static (name, position) => (name, position)).ToDictionary(comparer: StringComparer.Ordinal, elementSelector: static pair => pair.position, keySelector: static pair => pair.name);
        var membership = Part(weights: Bind(members: working, ordinals: ordinals));
        var groups = new List<AnatomyGroup>();
        // The members that use any state: a call to one that uses none carries no tie.
        var called = working.Where(predicate: static member => (member.Touches.Count > 0)).GroupBy(keySelector: static member => member.Id, comparer: StringComparer.Ordinal).ToDictionary(comparer: StringComparer.Ordinal, elementSelector: static members => members.First().Name, keySelector: static members => members.Key);

        foreach (var parted in names.GroupBy(keySelector: name => membership[ordinals[name]])) {
            var state = parted.ToHashSet(comparer: StringComparer.Ordinal);
            var inside = new List<AnatomyMember>();
            var bridges = new List<(AnatomyMember Member, int Count)>();

            foreach (var member in working) {
                var mine = member.Touches.Keys.Count(predicate: state.Contains);

                if (mine == 0) { continue; }
                if (member.Touches.Keys.All(predicate: name => (state.Contains(item: name) || !ordinals.ContainsKey(key: name)))) { inside.Add(item: member); } else { bridges.Add(item: (member, mine)); }
            }

            var within = inside.Sum(selector: member => member.Touches.Keys.Count(predicate: state.Contains));
            var across = bridges.Sum(selector: static bridge => bridge.Count);

            var own = inside.Select(selector: static member => member.Id).ToHashSet(comparer: StringComparer.Ordinal);

            groups.Add(item: new AnatomyGroup(
                CalledBy: [.. working.Where(predicate: member => (!own.Contains(item: member.Id) && member.Calls.Overlaps(other: own))).Select(selector: static member => member.Name).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)],
                CallsOut: [.. inside.SelectMany(selector: static member => member.Calls).Where(predicate: id => (!own.Contains(item: id) && called.ContainsKey(key: id))).Select(selector: id => called[id]).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)],
                Bridges: [.. bridges.OrderByDescending(keySelector: static bridge => bridge.Count).ThenBy(comparer: StringComparer.Ordinal, keySelector: static bridge => bridge.Member.Name).Select(selector: static bridge => bridge.Member)],
                Leaks: ((double)across / Math.Max(val1: 1, val2: (within + across))),
                Members: [.. inside.OrderByDescending(keySelector: static member => member.Lines)],
                Needs: [.. inside.SelectMany(selector: static member => member.Touches.Keys).Where(predicate: name => (!state.Contains(item: name) && uses.ContainsKey(key: name))).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)],
                ReadBy: [.. state.SelectMany(selector: name => (type.StateReachedBy.TryGetValue(key: name, value: out var users) ? users : [])).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)],
                State: [.. state.Order(comparer: StringComparer.Ordinal)]
            ));
        }

        return new AnatomyGroups(
            Groups: [.. groups.OrderBy(keySelector: static group => ((group.State.Count < 3) ? 1 : 0)).ThenBy(keySelector: static group => group.Ties).ThenByDescending(keySelector: static group => group.State.Count)],
            Shared: shared,
            Unused: unused
        );
    }
}
