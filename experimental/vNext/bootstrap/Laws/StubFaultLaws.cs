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
    /// <summary>The os module's calls that change the disk, what each gives when the disk refuses it, and the paths it is given.</summary>
    static readonly (string Head, string Name, string Refused, string Paths)[] Writes = [
        ("export fn open_new(path: ptr) -> u64 {", "create", "0", "path, null"), ("export fn write(file: u64, bytes: ptr, count: u64) -> bool {", "write", "false", "null, null"),
        ("export fn sync(file: u64) -> bool {", "sync", "false", "null, null"), ("export fn rename(from: ptr, to: ptr, replace: bool) -> bool {", "rename", "false", "from, to"),
        ("export fn remove(path: ptr) -> bool {", "remove", "false", "path, null"), ("export fn make_dir(path: ptr) -> bool {", "mkdir", "false", "path, null"),
        ("export fn sync_dir(path: ptr) -> bool {", "syncdir", "false", "path, null"), ("export fn make_executable(path: ptr) -> bool {", "chmod", "false", "path, null"),
    ];

    /// <summary>What the os module lacks to fail: a process ended at once, an error that says the disk is full, and half of a write.</summary>
    static (string Foreign, string Body) Failing => Windows
        ? ("foreign win64 \"kernel32.dll\" {\n  fn GetEnvironmentVariableA(name: ptr, buffer: ptr, size: u32) -> u32\n  fn TerminateProcess(process: ptr, code: u32) -> i32\n",
            "fn asked(buffer: ptr) -> u32 { return GetEnvironmentVariableA(\"PUCK_FAULT\", buffer, 64) }\nfn end_now() { TerminateProcess(GetCurrentProcess(), 77) }\nfn refuse() { SetLastError(112) }\nfn halved(file: u64, bytes: ptr, count: u64) { WriteFile(ptr(file), bytes, u32(min(count, 1048576)), stack(8), null) }\n")
        : ("foreign sysv \"libc.so.6\" {\n  fn sys_getenv(name: ptr) -> ptr as \"getenv\" version \"GLIBC_2.2.5\"\n",
            "fn asked(buffer: ptr) -> u32 {\n  let value = sys_getenv(\"PUCK_FAULT\")\n  if u64(value) == 0 { return 0 }\n  var n: u32 = 0\n  while n < 60 and load(u8, value + n) != 0 bound 60 {\n    store(u8, buffer + n, load(u8, value + n))\n    n = n + 1\n  }\n  return n\n}\nfn end_now() { sys_exit_now(77) }\nfn refuse() { store(i32, sys_errno(), 28) }\nfn halved(file: u64, bytes: ptr, count: u64) { sys_write(fd(file), bytes, count) }\n");

    static string OsText => File.ReadAllText(Path.Combine(Src, "stub", Windows ? "win" : "linux", "os.puck"));

    /// <summary>The text with one place in it changed.</summary>
    static string Once(string text, string from, string to) {
        Assert.Equal(2, text.Split(from).Length, $"'{from}' is in the module once");
        return text.Replace(from, to, StringComparison.Ordinal);
    }

    /// <summary>
    /// This machine's os module for a stub in the laws' own process: whoever's address is in the cell 'watcher' is asked before each of those calls, and answers
    /// 0 to go on, 1 for the disk to refuse it, 3 for half of a write. It hears what the stub says, and decides whether this file system can sync a directory.
    /// </summary>
    internal static string WatchedOs() {
        var text = OsText;
        foreach (var (head, name, refused, paths) in Writes) {
            text = Once(text, head, $"{head}\n  let fate = step(\"{name}\", {paths}, 0){(name == "write" ? "\n  if fate == 3 { halved(file, bytes, count / 2) }" : "")}\n  if fate != 0 {{\n    refuse()\n    return {refused}\n  }}\n ");
        }
        text = Once(text, "export fn cannot_sync_dir() -> bool {", "export fn cannot_sync_dir() -> bool {\n  if step(\"unsynced\", null, null, 0) != 0 { return true }\n ");
        text = Once(text, "export fn out(bytes: ptr, count: u64) -> bool {", "export fn out(bytes: ptr, count: u64) -> bool {\n  if step(\"said\", bytes, null, count) != 0 { return true }\n ");
        var (foreign, body) = Failing;
        return Once(text, foreign[..(foreign.IndexOf('\n') + 1)], foreign) + $$"""


            cell watcher
            foreign puck { fn watched(what: ptr, path: ptr, to: ptr, count: u64) -> u32 }
            fn step(what: ptr, path: ptr, to: ptr, count: u64) -> u32 {
              let door = load(ptr, address(watcher))
              return if u64(door) == 0 then 0 else watched(door, what, path, to, count)
            }
            {{body}}
            """.ReplaceLineEndings("\n");
    }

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
            (Writes[3].Head, "replace and special(119)", "refuse() return false"),
            (Writes[3].Head, "replace and special(112)", "out(\"paused\\n\", 7) sleep_ms(3000)"),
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
        var platform = Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux;
        (string, byte[]) Named(string path) => (Hex(Digest.Of(File.ReadAllBytes(path))), File.ReadAllBytes(path));
        return (FaultyProgram("selector", "Selector", 's', SelectorFiles), Named(FaultyProgram("stub-a", "Stub", 'a', StubFiles(platform))),
            Named(FaultyProgram("stub-b", "Stub", 'b', ReleaseFiles(platform), RootModule([.. Convert.FromHexString(Releases.Root), 2]))));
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

    static void CopyStore(string from, string to) {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        }
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        }
    }

    const string FaultWorld = "a world this machine made";

    /// <summary>
    /// A node that plays its one world as the real one does (spec/input.md §4, Resume), for a tick: it resumes after the newer checkpoint, or the
    /// older when that is damaged or missing, calls itself healthy, keeps the checkpoint a tick later, and says its release. With neither, or
    /// one it cannot read now, the world does not start.
    /// </summary>
    static string Keeper(int k) => $$"""
          host.ready()
          let world = boot + 96 + 32
          let newer = boot + 96 + 168
          var from = newer
          var tick: u64 = 0
          var genesis = load(u32, boot + 88) == 1
          for i in 0..32 { if load(u8, newer + i) != 0 { genesis = false } }
          if not genesis {
            if load(u32, boot + 88) != 1 { host.log("release {{k}}", 9)  return 0 }
            let length = stack(8)
            var found = false
            for k in 0..2 {
              from = newer + u64(k) * 32
              let fetched = host.fetch(from)
              if fetched == 4 { host.log("the checkpoint is busy", 22)  return 0 }
              if fetched == 0 {
                let bytes = host.object(from, length)
                if bytes != null and load(u64, length) == 175 and host.fetch(bytes + 143) == 0 {
                  tick = load(u64, bytes + 55)
                  found = true
                  break
                }
              }
              host.log("a checkpoint is refused", 23)
            }
            if not found { host.log("the world does not start", 24)  return 0 }
          }
          let body = stack(176)
          let tag: ptr = "puck.checkpoint.v2"
          for i in 0..175 { store(u8, body + i, 0) }
          for i in 0..18 { store(u8, body + i, load(u8, tag + i)) }
          for i in 0..32 { store(u8, body + 19 + i, load(u8, world + i)) }
          store(u64, body + 55, wrap(tick + 1))
          let digest = stack(32)
          if host.store(body + 55, 8, body + 143) == 0 and host.store(body, 175, digest) == 0 { host.checkpoint(world, from, digest) }
          host.log("release {{k}}", 9)
          return 0
        """;

    /// <summary>A checkpoint as <see cref="Keeper"/> keeps it, and its snapshot.</summary>
    static (byte[] Checkpoint, byte[] Snapshot) KeptAt(Digest world, ulong tick) {
        var snapshot = BitConverter.GetBytes(tick);
        return (new Checkpoint(world, 0, tick, Digest.Zero, Digest.Zero, default, Digest.Of(snapshot)).Encode(), snapshot);
    }

    /// <summary>The tick of the checkpoint the store's record names for its one world, whole in the store, its snapshot too.</summary>
    static ulong KeptTick(string store) {
        byte[] Whole(Digest name) {
            var bytes = File.ReadAllBytes(Path.Combine(store, "objects", Hex(name)));
            Assert.Equal(name, Digest.Of(bytes), "a kept object is whole");
            return bytes;
        }
        var c = Checkpoint.Decode(Whole(RecordOf(store).Checkpoints.Single().Checkpoint));
        Whole(c.Snapshot);
        return c.Tick;
    }

    static (string Family, byte[] Plan)[] OneWorld => [("slice", WorldPlan(Encoding.ASCII.GetBytes("a"), Encoding.ASCII.GetBytes("b")))];

    /// <summary>A store at the channel's head whose one world has been played to tick 5: its checkpoint there continued the one at 4.</summary>
    static string PlayedStore(string name, HostileChannel channel, (string Hex, byte[] Bytes) stub) {
        var world = Digest.Of(Encoding.ASCII.GetBytes(FaultWorld));
        var (four, five) = (KeptAt(world, 4), KeptAt(world, 5));
        var store = StoreAt(name, channel, stub, $"world slice {new string('0', 32)} {world}\n{new InstalledCheckpoint(world, Digest.Of(five.Checkpoint)) { Older = Digest.Of(four.Checkpoint) }.Line}");
        foreach (var bytes in new[] { four.Checkpoint, four.Snapshot, five.Checkpoint, five.Snapshot }) {
            Put(store, bytes);
        }
        return store;
    }
}
