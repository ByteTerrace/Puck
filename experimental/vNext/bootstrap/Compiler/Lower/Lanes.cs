using Puck.Formats;
using Puck.Pir;
using Selector = Puck.Compiler.X64.Selector;

namespace Puck.Compiler;

/// <summary>
/// Reads and writes four adjacent lanes of memory as one packed vector: scalar loads whose values only fill lanes of packed vectors become one
/// load of the vector they lie in and an extract of each lane, and four scalar stores of lanes of packed vectors become the vector of those
/// lanes and one store. The selector makes each vector built from such lanes with one shuffle, so a vector built from memory takes loads and
/// shuffles in place of a lane insert for each lane, and a vector written to memory takes shuffles and stores in place of a lane extract for
/// each lane.
/// </summary>
/// <remarks>
/// A window is four accesses of one kind (<c>u32</c> or <c>u64</c>, <c>s</c> bytes) through one address at offsets <c>o</c>, <c>o + s</c>,
/// <c>o + 2s</c> and <c>o + 3s</c>, in one run of expressions and accesses of one direction, with no access between its first and last lane but
/// lanes of other windows. A read window stands where its first load stood and reads the bytes its loads read; a lane may be read twice, and
/// every vector built from its lanes must be one shuffle of at most two windows' lanes. A write window stands where its last store stood and
/// writes the bytes its stores wrote, one store a lane, when one shuffle makes the vector of its lanes and every store between writes other
/// bytes through the same address. In node code a window reads or writes its four lanes in one access, in no order among themselves
/// (spec/pir.md §3.4).
/// </remarks>
public static class Lanes {
    /// <summary>
    /// Four lanes of memory as one vector: each access and the lane it reads or writes (a store a lane; a lane may be read twice), and the
    /// access the window stands in place of (for reads the first, for writes the last).
    /// </summary>
    sealed record Window(Value Vector, Value Address, int Offset, List<(Instr Access, int Lane)> Lanes, Instr At) {
        /// <summary>The accesses of the window's direction between its first and last lane that are not its own.</summary>
        public List<Instr> Between { get; init; } = [];
    }

    public static Function Run(Function f) {
        var all = Rewrite.All(f.Body).ToList();
        if (!all.Any(i => i is Construct c && Selector.Packed(c.Result.Type) || i is Extract e && Selector.Packed(e.Vector.Type))) {
            return f;
        }
        var users = new Dictionary<string, List<Instr>>(StringComparer.Ordinal);
        var made = new Dictionary<string, Instr>(StringComparer.Ordinal);
        foreach (var i in all) {
            foreach (var u in i.Uses) {
                if (!users.TryGetValue(u.Name, out var list)) {
                    users[u.Name] = list = [];
                }
                list.Add(i);
            }
            foreach (var d in i.Defines) {
                made[d.Name] = i;
            }
        }

        // A lane load's value only fills lanes of packed vectors of its kind; a lane store's value is a lane of a packed vector of its kind.
        bool Filling(Load l) => l.Result.Type is { IsVector: false, Kind: Kind.U32 or Kind.U64 } t && users.TryGetValue(l.Result.Name, out var us)
            && us.All(u => u is Construct c && c.Result.Type == PType.Vec(t.Kind, 4));
        Extract? Emptying(Pir.Store s) => s.Stored.Type is { IsVector: false, Kind: Kind.U32 or Kind.U64 } t && made.GetValueOrDefault(s.Stored.Name) is Extract e
            && e.Vector.Type == PType.Vec(t.Kind, 4) ? e : null;

        var reads = new List<Window>();
        var writes = new List<Window>();
        foreach (var r in Regions(f.Body)) {
            Find(r.Body, i => i is Load l && Filling(l), true, reads);
            Find(r.Body, i => i is Pir.Store s && Emptying(s) is not null, false, writes);
        }

        // Each lane load as the window lane it becomes; a window stays only while every vector its lanes fill is one shuffle of windows' lanes.
        var lane = new Dictionary<string, (Window Window, int Lane)>(StringComparer.Ordinal);
        foreach (var w in reads) {
            foreach (var (l, k) in w.Lanes) {
                lane[((Load)l).Result.Name] = (w, k);
            }
        }
        writes.RemoveAll(w => Selector.Shuffling(w.Vector.Type, [.. w.Lanes.Select(s => Emptying((Pir.Store)s.Access)!).Select(e => (e.Vector, e.Lane))]) is null);
        var written = new HashSet<Instr>(writes.SelectMany(w => w.Lanes.Select(l => l.Access)), ReferenceEqualityComparer.Instance);
        void Unread(Window w) {
            reads.Remove(w);
            foreach (var (l, _) in w.Lanes) {
                lane.Remove(((Load)l).Result.Name);
            }
        }
        // A window moves its lanes past no access but the lanes of other windows, so it keeps the order of every other access.
        for (var dropped = true; dropped;) {
            dropped = false;
            foreach (var c in all.OfType<Construct>().Where(c => c.Parts.Any(p => lane.ContainsKey(p.Name)))) {
                if (c.Parts.All(p => lane.ContainsKey(p.Name)) && Selector.Shuffling(c.Result.Type, [.. c.Parts.Select(p => (lane[p.Name].Window.Vector, lane[p.Name].Lane))]) is not null) {
                    continue;
                }
                foreach (var w in c.Parts.Where(p => lane.ContainsKey(p.Name)).Select(p => lane[p.Name].Window).Distinct().ToList()) {
                    Unread(w);
                }
                dropped = true;
            }
            foreach (var w in reads.Where(w => w.Between.Any(b => !lane.ContainsKey(((Load)b).Result.Name))).ToList()) {
                Unread(w);
                dropped = true;
            }
            foreach (var w in writes.Where(w => w.Between.Any(b => !written.Contains(b))).ToList()) {
                writes.Remove(w);
                written.ExceptWith(w.Lanes.Select(l => l.Access));
                dropped = true;
            }
        }
        if (reads.Count == 0 && writes.Count == 0) {
            return f;
        }

        // Instructions compare by value, and two stores can be equal: these hold the instructions themselves.
        var placed = new Dictionary<Instr, Window>(ReferenceEqualityComparer.Instance);
        foreach (var w in reads.Concat(writes)) {
            placed.Add(w.At, w);
        }
        var gone = written;
        Region Of(Region r) {
            var body = new List<Instr>();
            foreach (var i in r.Body) {
                if (placed.TryGetValue(i, out var w) && i is Load) {
                    body.Add(new Load(w.Vector, w.Address, w.Offset) { Mark = i.Mark });
                } else if (placed.TryGetValue(i, out w)) {
                    body.Add(new Construct(w.Vector, new([.. w.Lanes.Select(s => ((Pir.Store)s.Access).Stored)])) { Mark = i.Mark });
                    body.Add(new Pir.Store(w.Vector, w.Address, w.Offset) { Mark = i.Mark });
                }
                if (i is Load l && lane.TryGetValue(l.Result.Name, out var at)) {
                    body.Add(new Extract(l.Result, at.Window.Vector, at.Lane) { Mark = i.Mark });
                } else if (!gone.Contains(i)) {
                    body.Add(Rewrite.Map(i, v => v, v => v, Of));
                }
            }
            return r with { Body = body.ToArray() };
        }
        return f with { Body = Of(f.Body) };
    }

    static IEnumerable<Region> Regions(Region r) => r.Body.SelectMany(i => i.Regions.SelectMany(Regions)).Prepend(r);

    /// <summary>Adds to <paramref name="windows"/> the windows of lanes in <paramref name="body"/>, a run of reads or of writes at a time.</summary>
    static void Find(IReadOnlyList<Instr> body, Func<Instr, bool> isLane, bool reading, List<Window> windows) {
        for (var start = 0; start < body.Count;) {
            // A run holds expressions and accesses of its own direction only.
            var end = start;
            while (end < body.Count && (Values.IsExpression(body[end]) || (reading ? body[end] is Load : body[end] is Pir.Store))) {
                end++;
            }
            foreach (var group in Enumerable.Range(start, end - start).Where(k => isLane(body[k])).GroupBy(k => (Address(body[k]).Name, Element(body[k]).Kind))) {
                var at = group.GroupBy(k => Offset(body[k])).ToDictionary(g => g.Key, g => g.ToList());
                var size = group.Key.Kind.Size;
                foreach (var o in at.Keys.Order().ToList()) {
                    var offsets = Enumerable.Range(0, 4).Select(k => o + k * size).ToArray();
                    if (!offsets.All(x => at.TryGetValue(x, out var ks) && (reading || ks.Count == 1))) {
                        continue;
                    }
                    var lanes = offsets.SelectMany((x, k) => at[x].Select(i => (Index: i, Lane: k))).ToList();
                    if (!reading && !Apart(body, [.. lanes.Select(l => l.Index)], o, 4 * size)) {
                        continue;
                    }
                    foreach (var x in offsets) {
                        at.Remove(x);
                    }
                    var (least, most) = (lanes.Min(l => l.Index), lanes.Max(l => l.Index));
                    var stand = reading ? least : most;
                    var named = body[stand] switch { Load l => l.Result.Name, Pir.Store s => s.Stored.Name, _ => "" };
                    windows.Add(new Window(new($"{named}^lanes", PType.Vec(group.Key.Kind, 4)), Address(body[stand]), o, [.. lanes.Select(l => (body[l.Index], l.Lane))], body[stand]) {
                        Between = [.. Enumerable.Range(least + 1, Math.Max(0, most - least - 1)).Where(k => body[k] is Load or Pir.Store && !lanes.Exists(l => l.Index == k)).Select(k => body[k])],
                    });
                }
            }
            start = end + 1;
        }
    }

    /// <summary>Whether every store between the first and last of <paramref name="lanes"/> other than they writes outside the window's bytes through the same address.</summary>
    static bool Apart(IReadOnlyList<Instr> body, int[] lanes, int offset, int bytes) {
        var address = Address(body[lanes[0]]).Name;
        for (var k = lanes.Min() + 1; k < lanes.Max(); k++) {
            if (body[k] is Pir.Store s && !lanes.Contains(k)
                && (s.Address.Name != address || s.Offset + s.Stored.Type.Kind.Size * s.Stored.Type.Lanes > offset && s.Offset < offset + bytes)) {
                return false;
            }
        }
        return true;
    }

    static Value Address(Instr i) => i switch { Load l => l.Address, Pir.Store s => s.Address, _ => throw new InvalidOperationException() };
    static int Offset(Instr i) => i switch { Load l => l.Offset, Pir.Store s => s.Offset, _ => throw new InvalidOperationException() };
    static PType Element(Instr i) => i switch { Load l => l.Result.Type, Pir.Store s => s.Stored.Type, _ => throw new InvalidOperationException() };
}
