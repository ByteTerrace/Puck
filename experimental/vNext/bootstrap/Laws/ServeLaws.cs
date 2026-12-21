using System.Collections.Concurrent;
using System.Diagnostics;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>What <c>puckc serve</c> and <c>puckc run</c> do with the saves of an author, without a node.</summary>
public static class ServeLaws {
    const string Small = """
        module Small
        state { n: u32 = 0 }
        tick { n = wrap(n + 1) }
        example {
          let own = stack(State)
          tick(own = &own)
          own.n < 3
        }
        world small {
          rate 60
          Small()
          budget { cpu 64 KiB, gpu 1 MiB }
        }

        """;

    /// <summary>
    /// Each save is published as a build from nothing makes it. A file that is empty for 20 ms of its save draws no message, a failing example
    /// is told after the build it stands in and no more after the next, and a file is replaced although a reader has it open.
    /// The server has more patience here than an author needs: on a busy machine the writer can be held up between emptying the file and filling it.
    /// </summary>
    public static void Saves() {
        var directory = Directory.CreateTempSubdirectory("puck-serve-").FullName;
        try {
            var file = Path.Combine(directory, "small.puck");
            File.WriteAllText(file, Small);
            var (said, published) = (new BlockingCollection<string>(), new BlockingCollection<Compiled>());
            using var stop = new CancellationTokenSource();
            var serving = Task.Run(() => new Serve([directory], directory, said.Add, publish: c => { published.Add(c); return true; }, patience: 10_000).Run(stop.Token));
            List<string> Until(string line) {
                var before = new List<string>();
                while (said.TryTake(out var one, TimeSpan.FromSeconds(30))) {
                    before.Add(one);
                    if (one.Contains(line, StringComparison.Ordinal)) return before;
                }
                throw new LawFailure($"`serve` did not say `{line}` in 30 seconds, but:\n{string.Join('\n', before)}");
            }
            Until("Watching");
            published.Take();
            foreach (var (step, emptied, fails) in new (string, int, bool?)[] { ("1 + 1", 0, false), ("3", 0, true), ("2", 20, false), ("4", 20, true), ("1", 0, null) }) {
                var text = Small.Replace("n + 1", $"n + {step}", StringComparison.Ordinal);
                using (var save = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) {
                    Thread.Sleep(emptied);
                    save.Write(System.Text.Encoding.UTF8.GetBytes(text));
                }
                var lines = Until("module changes: Small");
                Assert.True(!lines.Any(l => l.Contains("error", StringComparison.Ordinal)), $"`n + {step}`, empty for {emptied} ms: a save that is right draws a message:\n{string.Join('\n', lines)}");
                // The last save takes all the edits back, and what its example gives is known.
                if (fails is { } does) Assert.Equal(does, Until("ran 1 test").Any(l => l.Contains("X004", StringComparison.Ordinal)), $"`n + {step}`: whether its example is told to fail");
                var made = published.Take().Modules["Small"].Image;
                Assert.Equal(new Session().Compile([new Source("small.puck", text)], false).Modules["Small"].Image, made, $"`n + {step}`: the image that is published");
            }
            stop.Cancel();
            serving.Wait();
            var held = Path.Combine(directory, "held");
            File.WriteAllText(held, "before");
            var reader = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var closing = Task.Run(() => { Thread.Sleep(20); reader.Dispose(); });
            Files.Whole(held, "after"u8.ToArray());
            closing.Wait();
            Assert.Equal("after", File.ReadAllText(held), "a file that a reader held for 20 ms");
            Console.WriteLine("serve/saves: 5 saves published as made from nothing, 2 of them through an empty file; 2 failing examples told and withdrawn; a held file replaced");
        } finally {
            Directory.Delete(directory, true);
        }
    }
}
