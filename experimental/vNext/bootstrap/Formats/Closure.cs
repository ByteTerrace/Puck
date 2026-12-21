namespace Puck.Formats;

/// <summary>
/// Computes the transitive set of content digests referenced by a collection of plans.
/// </summary>
/// <remarks>
/// Collects code images, layout descriptors (blocks, seats, ports, exports), frame programs, and the shader digests named inside each frame program.
/// </remarks>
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
            foreach (var a in p.Asks) {
                Add(a.Question);
                Add(a.Answer);
            }
            foreach (var a in p.Answers) {
                Add(a.Question);
                Add(a.Reply);
            }
            foreach (var f in p.FramePrograms) {
                Add(f.Program);
                foreach (var pass in FrameProgram.Decode(product(f.Program)).Passes) {
                    Add(pass.Vertex);
                    Add(pass.Fragment);
                }
            }
        }
        return [.. names];
    }
}
