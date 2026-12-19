using System.Diagnostics;
using System.Text;
using Puck.Compiler;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// A kill or a failing disk at every step that writes (spec/release.md §4 and §5). The programs are the release's own but for their os module,
/// whose calls that change the disk are counted: at the one a law names, the process ends there, or the disk refuses it, or refuses everything
/// from there on as a full one does. Every step is tried in turn, until a run passes its last, and each is followed by an ordinary launch.
/// </summary>
public static partial class StubLaws {
    /// <summary>This machine's os module with a step before each of those calls. The process called <paramref name="who"/> obeys PUCK_FAULT=&lt;who&gt;&lt;mode&gt;&lt;step&gt;, and every one who *.</summary>
    static string FaultyOs(char who) {
        var text = OsText;
        foreach (var (head, name, refused, _) in Writes) {
            var half = name == "write" ? "\n  if fate == 3 {\n    halved(file, bytes, count / 2)\n    end_now()\n  }" : "";
            text = Once(text, head, $"{head}\n  let fate = step(\"{name}\", {(name is "create" or "write" or "mkdir" ? "true" : "false")}){half}\n  if fate == 1 {{ return {refused} }}\n ");
        }
        text = Once(text, "export fn unix_seconds() -> u64 {", "export fn unix_seconds() -> u64 {\n  let told = told_clock()\n  if told != 0 { return told }\n ");
        // Independent of the write sweep, pause a replacement or refuse a particular reservation or child start.
        foreach (var (head, condition, action) in new[] {
            (Writes[3].Head, "special(119)", "refuse() return false"),
            (Writes[3].Head, "special(112)", "out(\"paused\\n\", 7) sleep_ms(3000)"),
            ("export fn reserve(bytes: u64) -> ptr {", "bytes == 1048576 and special(109)", "return null"),
            ("export fn run_program(path: ptr, arguments: ptr, n: u32) -> u64 {", "special(120)", "return 0x100000000 }\n  if special(113) { end_now()"),
            ("export fn sync_dir(path: ptr) -> bool {", "special(121)", "var i: u64 = 0 while i < 1024 and load(u8, path + i) != 0 bound 1024 { i = i + 1 } out(path, i) out(\"\\n\", 1)"),
        }) {
            text = Once(text, head, $"{head}\n  if {condition} {{ {action} }}\n ");
        }
        var (foreign, body) = Failing;
        text = Once(text, foreign[..(foreign.IndexOf('\n') + 1)], foreign);
        // k: killed before the step. h: killed half way through it, when it writes. f: the step fails. d: the disk is full from the step on.
        return text + $$"""


            cell steps
            {{body}}
            cell calls
            fn special(mode: u8) -> bool {
              let text = stack(64)
              if asked(text) != 3 or load(u8, text) != {{(int)who}} or load(u8, text + 1) != mode { return false }
              return mode == 121 or wrap(add(u32, address(calls), 1) + 49) == u32(load(u8, text + 2))
            }
            // c: the wall clock says this many seconds, and nothing fails.
            fn told_clock() -> u64 {
              let text = stack(64)
              let n = asked(text)
              if n < 3 or n > 20 or load(u8, text + 1) != 99 { return 0 }
              var seconds: u64 = 0
              for i in 2..n bound 20 { seconds = wrap(seconds * 10 + u64(load(u8, text + i)) - 48) }
              return seconds
            }
            fn step(what: ptr, grows: bool) -> u32 {
              let text = stack(64)
              let n = asked(text)
              if n < 3 or n > 20 or (load(u8, text) != {{(int)who}} and load(u8, text) != 42) { return 0 }
              if load(u8, text + 1) == 99 or load(u8, text + 1) > 107 { return 0 }
              var at: u32 = 0
              for i in 2..n bound 20 { at = wrap(at * 10 + u32(load(u8, text + i)) - 48) }
              let now = wrap(add(u32, address(steps), 1) + 1)
              let mode = load(u8, text + 1)
              if now < at or (now > at and mode != 100) { return 0 }
              if now == at {
                out("FAULT at ", 9)
                var length: u64 = 0
                while length < 16 and load(u8, what + length) != 0 bound 16 { length = length + 1 }
                out(what, length)
                out("\n", 1)
              }
              if mode == 107 { end_now() }
              if mode == 104 { return 3 }
              if mode == 100 and not grows { return 0 }
              refuse()
              return 1
            }
            """.ReplaceLineEndings("\n");
    }

    static string FaultyProgram(string name, string module, char who, IEnumerable<string> files, string rootSource = "", string? system = null) {
        var os = Path.Combine(Src, "stub", Windows ? "win" : "linux", "os.puck");
        var sources = files.Where(f => Path.GetFullPath(f) != Path.GetFullPath(os) && (rootSource.Length == 0 || Path.GetFileName(f) != "root.puck"))
            .Select(f => new Source(Path.GetRelativePath(Src, f).Replace('\\', '/'), File.ReadAllText(f))).Append(new Source("stub/os.puck", system ?? FaultyOs(who)));
        if (rootSource.Length != 0) {
            sources = sources.Append(new Source("stub/root.puck", rootSource));
        }
        var c = new Session().Compile([.. sources], false);
        Assert.True(c.Succeeded, $"{name}:\n{string.Join("\n", c.Diagnostics)}");
        var platform = Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux;
        var image = Builder.Executable(c.Modules[module], c.Modules, platform);
        var path = Path.Combine(Fresh(Path.Combine("faulty", name)), name + (Windows ? ".exe" : ""));
        File.WriteAllBytes(path, Windows ? PeWriter.Write(image) : ElfWriter.Write(image));
        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }

    static IEnumerable<string> SelectorFiles => Directory.GetFiles(Path.Combine(Src, "std"), "*.puck").Concat(Directory.GetFiles(Path.Combine(Src, "selector"), "*.puck"))
        .Concat(new[] { "gates.puck", "cas.puck", "http.puck" }.Select(f => Path.Combine(Src, "stub", f)));

    static readonly Lazy<(string Selector, (string Hex, byte[] Bytes) A, (string Hex, byte[] Bytes) B)> Faulty = new(() => {
        (string, byte[]) Named(string path) => (Hex(Digest.Of(File.ReadAllBytes(path))), File.ReadAllBytes(path));
        return (FaultyProgram("selector", "Selector", 's', SelectorFiles), Named(FaultyProgram("stub-a", "Stub", 'a', Sources)),
            Named(FaultyProgram("stub-b", "Stub", 'b', Sources, $"module Root\nconst key: [u8; 98] = ({string.Join(", ", Convert.FromHexString(Releases.Root))}, 2)\nexport fn point() -> ptr {{ return address(key) }}\n")));
    });

    static async Task<Ran> RunFaulty(string fault, params string[] args) {
        var start = new ProcessStartInfo(Faulty.Value.Selector) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) {
            start.ArgumentList.Add(a);
        }
        start.Environment["PUCK_FAULT"] = fault;
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync();
        using var late = new CancellationTokenSource(60_000);
        try {
            await p.WaitForExitAsync(late.Token);
        } catch (OperationCanceledException) {
            p.Kill(true);
            throw new LawFailure($"selector {string.Join(' ', args)} did not exit within a minute under {fault}");
        }
        return new Ran(p.ExitCode, await output);
    }

    static (string Family, byte[] Plan)[] OneWorld => [("slice", WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b")))];
}
