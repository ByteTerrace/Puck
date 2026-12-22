using System.Text.RegularExpressions;

namespace Puck.Compiler;

/// <summary>Tracks which plans a node runs, from the line that it logs for each plan that it was given.</summary>
/// <remarks>The next edit migrates from what runs. A plan that the node refused holds no state, so no later edit has to account for its fields.</remarks>
sealed partial class Runs {
    /// <summary>Longest time to wait for the node. It answers once it has prepared the plans, or found that it cannot.</summary>
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    readonly Dictionary<(string World, string Plan), WorldProduct> known = [];
    readonly Dictionary<string, WorldProduct> running = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> given = new(StringComparer.Ordinal);
    readonly HashSet<(string World, string Plan)> open = [];

    [GeneratedRegex(@"^world (\S+) [0-9a-f]{8}: plan ([0-9a-f]{8}) (accepted|refused) ")]
    private static partial Regex Answer();

    static string Name(WorldProduct w) => w.Plan.Hash.ToString()[..8];

    /// <summary>The builds of the plans that the node was given last and of those that it runs, to explain why a world stopped.</summary>
    readonly Dictionary<(string World, string Plan), Compiled> builds = [];

    /// <summary>Keeps the build of plans that the node is about to get, and drops those of plans that it neither runs nor was given last.</summary>
    public void Keep(Compiled made) {
        lock (known) {
            foreach (var key in builds.Keys.Where(k => !(running.TryGetValue(k.World, out var now) && Name(now) == k.Plan) && given.GetValueOrDefault(k.World) != k.Plan).ToList()) builds.Remove(key);
            foreach (var w in made.Worlds) builds[(w.World, Name(w))] = made;
        }
    }

    /// <summary>Returns the build that made this plan of a world, or null if it is not known any more.</summary>
    public (Compiled Made, WorldProduct World)? BuildOf(string world, string plan) {
        lock (known) return builds.TryGetValue((world, plan), out var made) ? (made, made.Worlds.Single(w => w.World == world)) : null;
    }

    /// <summary>Adds a plan that the node can name.</summary>
    public void Know(WorldProduct w) {
        lock (known) known[(w.World, Name(w))] = w;
    }

    /// <summary>Records that the node was given these plans. It answers for each one that it does not run yet, unless it was given the same plans before.</summary>
    public void Give(IEnumerable<WorldProduct> worlds) {
        lock (known) {
            var all = worlds.ToList();
            var same = all.All(w => given.GetValueOrDefault(w.World) == Name(w));
            foreach (var w in all) {
                Know(w);
                given[w.World] = Name(w);
                if (!same && !(running.TryGetValue(w.World, out var now) && Name(now) == Name(w))) open.Add((w.World, Name(w)));
            }
        }
    }

    /// <summary>Returns whether the node runs the plan of <paramref name="world"/> that it was given last.</summary>
    public bool Current(string world) {
        lock (known) return running.TryGetValue(world, out var now) && given.GetValueOrDefault(world) == Name(now);
    }

    /// <summary>Takes a line of the node. Returns the world if it says that the family runs another plan now.</summary>
    public WorldProduct? Hear(string line) {
        if (Answer().Match(line) is not { Success: true, Groups: var g }) return null;
        lock (known) {
            var key = (g[1].Value, g[2].Value);
            var now = g[3].Value == "accepted" && known.TryGetValue(key, out var w) && running.GetValueOrDefault(w.World) != w ? running[w.World] = w : null;
            open.Remove(key);
            Monitor.PulseAll(known);
            return now;
        }
    }

    /// <summary>Waits for the node's answers and makes what it runs the predecessors of <paramref name="session"/>. Returns false if an answer did not come in time.</summary>
    public bool Settle(Session session) {
        lock (known) {
            var until = Environment.TickCount64 + (long)Patience.TotalMilliseconds;
            while (open.Count > 0 && until - Environment.TickCount64 is > 0 and var left) Monitor.Wait(known, (int)left);
            var settled = open.Count == 0;
            open.Clear();
            foreach (var w in running.Values) session.Accept(w);
            return settled;
        }
    }
}
