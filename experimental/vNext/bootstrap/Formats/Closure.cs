namespace Puck.Formats;

/// <summary>
/// A release's closure (spec/release.md §1): every product a listed plan names, transitively: the images of its code
/// table, the layout descriptors of its blocks, seats, ports and exports, its frame programs, and what each frame program
/// names (shaders and push layouts). A stub names nothing.
/// </summary>
public static class Closure {
    public static IReadOnlyList<Digest> Of(IEnumerable<Plan> plans, Func<Digest, byte[]> product) {
        var names = new SortedSet<Digest>(Comparer<Digest>.Create((a, b) => string.CompareOrdinal(a.ToString(), b.ToString())));
        void Add(Digest d) {
            if (!d.IsZero) {
                names.Add(d);
            }
        }
        foreach (var p in plans) {
            foreach (var c in p.Code) {
                foreach (var i in c.Images) {
                    Add(i.Image);
                }
            }
            foreach (var b in p.Blocks) {
                Add(b.Layout);
            }
            foreach (var s in p.Seats) {
                Add(s.Layout);
            }
            foreach (var port in p.Ports) {
                Add(port.Layout);
            }
            foreach (var e in p.Exports) {
                Add(e.Layout);
            }
            foreach (var f in p.FramePrograms) {
                Add(f.Program);
                foreach (var pass in FrameProgram.Decode(product(f.Program)).Passes) {
                    Add(pass.Vertex);
                    Add(pass.Fragment);
                    Add(pass.Compute);
                    Add(pass.PushLayout);
                }
            }
        }
        return [.. names];
    }
}
