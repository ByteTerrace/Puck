using Puck.Compiler;

namespace Puck.Laws;

/// <summary>Edits functions that other modules call, in a constant and while they run, and requires every image built from them to follow.</summary>
public static class EditLaws {
    // The round and initial words of SHA-256 for the primes 2, 3 and 5 (FIPS 180-4).
    static readonly uint[] Cubes = [0x428a2f98, 0x71374491, 0xb5c0fbcf], Squares = [0x6a09e667, 0xbb67ae85, 0x3c6ef372];

    /// <summary>Builds std as it is, edited and restored, in one session, through products kept on disk, and from nothing.</summary>
    public static void Callees() {
        Source[] plain = [.. MappedModules.Sources("src/std"), new("ranks.puck", """
            module Ranks
            import Primes

            /// Returns a prime that is found while the program runs.
            export fn prime(rank: u32 in 0..1024) -> u32 { return Primes.nth(rank = rank) }

            """)];
        // `Sha256` calls `nth`, and `nth` calls `is_prime`. Each edit gives the first two primes, as indices into the words above.
        (string What, Source[] Sources, int First, int Second)[] steps = [
            ("as it is", plain, 0, 1),
            ("`nth` begins at 3", Edited("if rank == 0 { return 2 }", "if rank == 0 { return 3 }"), 1, 1),
            ("`is_prime` denies 3", Edited("if n & 1 == 0 { return n == 2 }", "if n & 1 == 0 { return n == 2 }\n  if n == 3 { return false }"), 0, 2),
            ("restored", plain, 0, 1),
        ];
        var session = new Session();
        var kept = Scratch.Fresh("kept");
        Formats.Digest? whole = null;
        foreach (var (what, sources, first, second) in steps) {
            var fresh = Built(new Session(), sources, what);
            foreach (var (count, words) in new[] { (64, Cubes), (8, Squares) }) {
                var table = fresh["Sha256"].Pir!.Tables.Single(t => t.Values.Count == count && t.Element.Kind == Formats.Kind.U32);
                Assert.Equal((words[first], words[second]), ((uint)table.Values[0], (uint)table.Values[1]), $"{what}: the first two of {count} words");
            }
            var shelf = new Shelf(kept);
            var (again, shelved) = (Built(session, sources, what), Built(new Session(shelf), sources, what));
            shelf.Write();
            foreach (var name in new[] { "Sha256", "Ranks" }) {
                Assert.Equal(fresh[name].Image, again[name].Image, $"{what}: the image of `{name}` in a session that built it before");
                Assert.Equal(fresh[name].Image, shelved[name].Image, $"{what}: the image of `{name}` with products kept on disk");
            }
            Assert.Equal(ReferenceEquals(sources, plain), fresh["Ranks"].Image == (whole ??= fresh["Ranks"].Image), $"{what}: whether `Ranks` has the image of the sources as they are");
        }

        Source[] Edited(string was, string now) {
            var found = 0;
            var all = plain.Select(s => {
                if (!s.Text.Contains(was, StringComparison.Ordinal)) return s;
                found++;
                return new Source(s.Path, s.Text.Replace(was, now, StringComparison.Ordinal));
            }).ToArray();
            Assert.Equal(1, found, $"sources that hold `{was}`");
            return all;
        }
    }

    static IReadOnlyDictionary<string, ModuleProduct> Built(Session session, Source[] sources, string what) {
        var made = session.Compile(sources, false);
        Assert.True(made.Succeeded, $"{what}:\n{string.Join('\n', made.Diagnostics)}");
        return made.Modules;
    }
}
