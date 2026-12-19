using System.Globalization;

namespace Puck.Laws;

public static partial class StubLaws {
    /// <summary>
    /// host.log gives whole lines whichever threads call it (spec/abi.md §5): four threads say 2,000 numbered lines each at once, and
    /// the stub's output is those lines, each alone and each thread's in order. A node's ticks and its frames are such threads.
    /// </summary>
    [Law("stub/log-lines")]
    public static void LogLines() {
        const int Threads = 4, Lines = 2000;
        var text = $$"""
            module Talk
            import Bytes
            state { ended: u32 = 0 }
            export fn run(host: Host, node: &State, boot: ptr) -> u32 {
              for i in 0..{{Threads}} { if host.thread(1, u64(i), 65536) == 0 { return 0 } }
              while node.ended < {{Threads}} bound 100000 { let woken = host.wait(address(node.ended), node.ended, 10000000) }
              return 0
            }
            export fn worker(host: Host, node: &State, who: u64) -> u32 {
              let line = stack(128)
              for i in 0..{{Lines}} {
                var at = Bytes.append(line, 0, "thread ")
                at = wrap(at + Bytes.decimal(line + at, who))
                at = Bytes.append(line, wrap(u32(at)), " says line ")
                at = wrap(at + Bytes.decimal(line + at, u64(i)))
                host.log(line, at)
              }
              let done = add(u32, address(node.ended), 1)
              host.wake(address(node.ended), 1)
              return 0
            }
            """ + "\n" + Talks();
        var c = new Compiler.Session().Compile([new Compiler.Source("talk.puck", text.ReplaceLineEndings("\n")), SourceFile(Path.Combine(Src, "std", "bytes.puck"))], true);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var store = Fresh("log-lines");
        foreach (var (_, bytes) in c.Products) {
            Put(store, bytes);
        }
        var (exit, output) = RunProgram(Linked.Value, "plan", store, c.Worlds.Single().Plan.Hash.ToString());
        Assert.Equal(0, exit, "the node's end");
        var said = output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var broken = said.Where(l => !System.Text.RegularExpressions.Regex.IsMatch(l, "^thread [0-3] says line [0-9]+$")).ToArray();
        Assert.True(broken.Length == 0 && said.Length == Threads * Lines, $"{said.Length} lines of {Threads * Lines}, {broken.Length} of them not whole, such as '{broken.FirstOrDefault()}'");
        for (var t = 0; t < Threads; t++) {
            var mine = said.Where(l => l[7] == '0' + t).Select(l => int.Parse(l[(l.LastIndexOf(' ') + 1)..], CultureInfo.InvariantCulture)).ToArray();
            Assert.True(mine.SequenceEqual(Enumerable.Range(0, Lines)), $"thread {t}'s lines come in order");
        }
    }

    static string Talks() => $$"""
        node Talker {
          os {{(Windows ? "windows" : "linux")}}
          rate 60
          worlds 1
          retiring 1
          entry Talk()
          budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
        }

        """;
}
