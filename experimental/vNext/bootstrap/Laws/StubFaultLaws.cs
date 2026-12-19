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
        ("export fn open_new(path: ptr) -> u64 {", "create", "0", "path = path, to = null"), ("export fn write(file: u64, bytes: ptr, count: u64) -> bool {", "write", "false", "path = null, to = null"),
        ("export fn sync(file: u64) -> bool {", "sync", "false", "path = null, to = null"), ("export fn rename(from: ptr, to: ptr, replace: bool) -> bool {", "rename", "false", "path = from, to = to"),
        ("export fn remove(path: ptr) -> bool {", "remove", "false", "path = path, to = null"), ("export fn make_dir(path: ptr) -> bool {", "mkdir", "false", "path = path, to = null"),
        ("export fn sync_dir(path: ptr) -> bool {", "syncdir", "false", "path = path, to = null"), ("export fn make_executable(path: ptr) -> bool {", "chmod", "false", "path = path, to = null"),
    ];

    /// <summary>What the os module lacks to fail: a process ended at once, an error that says the disk is full, and half of a write.</summary>
    static (string Foreign, string Body) Failing => Windows
        ? ("foreign win64 \"kernel32.dll\" {\n  fn GetEnvironmentVariableA(name: ptr, buffer: ptr, size: u32) -> u32\n  fn TerminateProcess(process: ptr, code: u32) -> i32\n",
            "fn asked(buffer: ptr) -> u32 { return GetEnvironmentVariableA(name = \"PUCK_FAULT\", buffer = buffer, size = 64) }\nfn end_now() { TerminateProcess(process = GetCurrentProcess(), code = 77) }\nfn refuse() { SetLastError(code = 112) }\nfn halved(file: u64, bytes: ptr, count: u64) { WriteFile(file = ptr(file), bytes = bytes, count = u32(min(count, 1048576)), written = stack(8), overlapped = null) }\n")
        : ("foreign sysv \"libc.so.6\" {\n  fn sys_getenv(name: ptr) -> ptr as \"getenv\" version \"GLIBC_2.2.5\"\n",
            "fn asked(buffer: ptr) -> u32 {\n  let value = sys_getenv(name = \"PUCK_FAULT\")\n  if u64(value) == 0 { return 0 }\n  var n: u32 = 0\n  while n < 60 and load(u8, value + n) != 0 bound 60 {\n    store(u8, buffer + n, load(u8, value + n))\n    n = n + 1\n  }\n  return n\n}\nfn end_now() { sys_exit_now(code = 77) }\nfn refuse() { store(i32, sys_errno(), 28) }\nfn halved(file: u64, bytes: ptr, count: u64) { sys_write(fd = fd(of = file), bytes = bytes, count = count) }\n");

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
            text = Once(text, head, $"{head}\n  let fate = step(what = \"{name}\", {paths}, count = 0){(name == "write" ? "\n  if fate == 3 { halved(file = file, bytes = bytes, count = count / 2) }" : "")}\n  if fate != 0 {{\n    refuse()\n    return {refused}\n  }}\n ");
        }
        text = Once(text, "export fn cannot_sync_dir() -> bool {", "export fn cannot_sync_dir() -> bool {\n  if step(what = \"unsynced\", path = null, to = null, count = 0) != 0 { return true }\n ");
        text = Once(text, "export fn out(bytes: ptr, count: u64) -> bool {", "export fn out(bytes: ptr, count: u64) -> bool {\n  if step(what = \"said\", path = bytes, to = null, count = count) != 0 { return true }\n ");
        var (foreign, body) = Failing;
        return Once(text, foreign[..(foreign.IndexOf('\n') + 1)], foreign) + $$"""


            cell watcher
            foreign puck { fn watched(what: ptr, path: ptr, to: ptr, count: u64) -> u32 }
            fn step(what: ptr, path: ptr, to: ptr, count: u64) -> u32 {
              let door = load(ptr, address(watcher))
              return if u64(door) == 0 then 0 else watched(at = door, what = what, path = path, to = to, count = count)
            }
            {{body}}
            """.ReplaceLineEndings("\n");
    }

    /// <summary>This machine's os module with a step before each of those calls. The process called <paramref name="who"/> obeys PUCK_FAULT=&lt;who&gt;&lt;mode&gt;&lt;step&gt;, and every one who *.</summary>
    static string FaultyOs(char who) {
        var text = OsText;
        foreach (var (head, name, refused, _) in Writes) {
            var half = name == "write" ? "\n  if fate == 3 {\n    halved(file = file, bytes = bytes, count = count / 2)\n    end_now()\n  }" : "";
            text = Once(text, head, $"{head}\n  let fate = step(what = \"{name}\", grows = {(name is "create" or "write" or "mkdir" ? "true" : "false")}){half}\n  if fate == 1 {{ return {refused} }}\n ");
        }
        text = Once(text, "export fn unix_seconds() -> u64 {", "export fn unix_seconds() -> u64 {\n  let told = told_clock()\n  if told != 0 { return told }\n ");
        // Independent of the write sweep, pause a replacement or refuse a particular reservation or child start.
        foreach (var (head, condition, action) in new[] {
            (Writes[3].Head, "replace and special(mode = 119)", "refuse() return false"),
            (Writes[3].Head, "replace and special(mode = 112)", "out(bytes = \"paused\\n\", count = 7) sleep_ms(milliseconds = 3000)"),
            ("export fn reserve(bytes: u64) -> ptr {", "bytes == 1048576 and special(mode = 109)", "return null"),
            ("export fn run_program(path: ptr, arguments: ptr, n: u32) -> u64 {", "special(mode = 120)", "return 0x100000000 }\n  if special(mode = 113) { end_now()"),
            ("export fn sync_dir(path: ptr) -> bool {", "special(mode = 121)", "var i: u64 = 0 while i < 1024 and load(u8, path + i) != 0 bound 1024 { i = i + 1 } out(bytes = path, count = i) out(bytes = \"\\n\", count = 1)"),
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
              if asked(buffer = text) != 3 or load(u8, text) != {{(int)who}} or load(u8, text + 1) != mode { return false }
              return mode == 121 or wrap(add(u32, address(calls), 1) + 49) == u32(load(u8, text + 2))
            }
            // c: the wall clock says this many seconds, and nothing fails.
            fn told_clock() -> u64 {
              let text = stack(64)
              let n = asked(buffer = text)
              if n < 3 or n > 20 or load(u8, text + 1) != 99 { return 0 }
              var seconds: u64 = 0
              for i in 2..n bound 20 { seconds = wrap(seconds * 10 + u64(load(u8, text + i)) - 48) }
              return seconds
            }
            fn step(what: ptr, grows: bool) -> u32 {
              let text = stack(64)
              let n = asked(buffer = text)
              if n < 3 or n > 20 or (load(u8, text) != {{(int)who}} and load(u8, text) != 42) { return 0 }
              if load(u8, text + 1) == 99 or load(u8, text + 1) > 107 { return 0 }
              var at: u32 = 0
              for i in 2..n bound 20 { at = wrap(at * 10 + u32(load(u8, text + i)) - 48) }
              let now = wrap(add(u32, address(steps), 1) + 1)
              let mode = load(u8, text + 1)
              if now < at or (now > at and mode != 100) { return 0 }
              if now == at {
                out(bytes = "FAULT at ", count = 9)
                var length: u64 = 0
                while length < 16 and load(u8, what + length) != 0 bound 16 { length = length + 1 }
                out(bytes = what, count = length)
                out(bytes = "\n", count = 1)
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

    /// <summary>
    /// Runs <paramref name="act"/> over a copy of <paramref name="template"/> with the fault at each step of each process in turn, until it
    /// passes the last one, and gives what followed to <paramref name="judge"/>. Every step is judged, so a failure names all that broke.
    /// </summary>
    static async Task Sweep(string name, string template, string whos, string modes, Func<string, string, Task<Ran>> act, Func<string, Ran, Task> judge) {
        var broken = new List<string>();
        var count = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var root = Fresh(name);
        async Task One(char who, char mode) {
            for (var step = 1; ; step++) {
                var fault = $"{who}{mode}{step}";
                var store = Path.Combine(root, fault);
                CopyStore(template, store);
                var ran = await act(store, fault);
                if (!ran.Output.Contains("FAULT at ", StringComparison.Ordinal)) {
                    lock (count) {
                        count[$"{who}{mode}"] = step - 1;
                    }
                    Directory.Delete(store, true);
                    return;
                }
                try {
                    await judge(store, ran);
                } catch (Exception e) when (e is LawFailure or Refusal or IOException) {
                    lock (count) {
                        broken.Add($"{fault}: {e.Message}\n    the run: {ran.Output.TrimEnd().Replace("\n", " | ", StringComparison.Ordinal)}");
                    }
                }
                Directory.Delete(store, true);
            }
        }
        await Task.WhenAll(whos.SelectMany(w => modes.Select(m => Task.Run(() => One(w, m)))));
        Console.WriteLine($"{name}: steps tried: {string.Join(", ", count.Select(c => $"{c.Key} {c.Value}"))}");
        Assert.True(count.Values.Max() > 0, "some step was tried");
        Assert.True(broken.Count == 0, $"{broken.Count} steps broke it:\n  {string.Join("\n  ", broken.Order(StringComparer.Ordinal).Take(200))}");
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
            if load(u32, boot + 88) != 1 { host.log(text = "release {{k}}", length = 9)  return 0 }
            let length = stack(8)
            var found = false
            for k in 0..2 {
              from = newer + u64(k) * 32
              let fetched = host.fetch(digest = from)
              if fetched == 4 { host.log(text = "the checkpoint is busy", length = 22)  return 0 }
              if fetched == 0 {
                let bytes = host.object(digest = from, length = length)
                if bytes != null and load(u64, length) == 175 and host.fetch(digest = bytes + 143) == 0 {
                  tick = load(u64, bytes + 55)
                  found = true
                  break
                }
              }
              host.log(text = "a checkpoint is refused", length = 23)
            }
            if not found { host.log(text = "the world does not start", length = 24)  return 0 }
          }
          let body = stack(176)
          let tag: ptr = "puck.checkpoint.v2"
          for i in 0..175 { store(u8, body + i, 0) }
          for i in 0..18 { store(u8, body + i, load(u8, tag + i)) }
          for i in 0..32 { store(u8, body + 19 + i, load(u8, world + i)) }
          store(u64, body + 55, wrap(tick + 1))
          let digest = stack(32)
          if host.store(bytes = body + 55, length = 8, digest = body + 143) == 0 and host.store(bytes = body, length = 175, digest = digest) == 0 { host.checkpoint(world = world, from = from, to = digest) }
          host.log(text = "release {{k}}", length = 9)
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

    /// <summary>What must hold after any failure: the store's objects are whole, the record is one, it keeps the player's world and a checkpoint of it, and the launch runs a release.</summary>
    static async Task<InstallRecord> LaunchAfter(string store, string server, string runs) {
        var ran = await RunFaulty("none", store, server);
        Assert.True(ran.Exit == 0 && ran.Output.Split('\n').Any(l => runs.Split('|').Contains(l)), $"the next launch runs {runs}; exit {ran.Exit}: {ran.Output.TrimEnd().Replace("\n", " | ", StringComparison.Ordinal)}");
        var record = InstallRecord.Parse(File.ReadAllText(Path.Combine(store, "install")));
        var world = Digest.Of(Encoding.ASCII.GetBytes(FaultWorld));
        Assert.True(record.Worlds.Any(w => w.World == world) && record.Checkpoints.Any(c => c.World == world), $"the player's world and its checkpoint are kept:\n{record.Text}");
        foreach (var file in Directory.GetFiles(Path.Combine(store, "objects"))) {
            Assert.Equal(Path.GetFileName(file), Hex(Digest.Of(File.ReadAllBytes(file))), "an object's bytes hash to its name");
        }
        Assert.True(KeptTick(store) >= 6, $"the world went on from tick 5 in this launch, if not in the one that failed: it is at {KeptTick(store)}");
        var left = Directory.Exists(Path.Combine(store, "tmp")) ? Directory.GetFiles(Path.Combine(store, "tmp")).Length : 0;
        Assert.Equal(0, left, "files left in tmp after the next launch");
        return record;
    }

    /// <summary>
    /// An update killed, or refused by the disk, at any step that writes: fetching an object, keeping it, staging the stub, replacing the
    /// record, the trial's promotion, a checkpoint. The next launch, with the channel or without it, runs a whole release, and the player's
    /// world and a checkpoint of it are there.
    /// </summary>
    [Law("stub/fault-update", Slow = true, Within = 240)]   // some 340 failed launches, each with two more after it
    public static void FaultUpdate() => FaultUpdateAsync().GetAwaiter().GetResult();

    static async Task FaultUpdateAsync() {
        var (_, a, b) = Faulty.Value;
        await using var channel = new HostileChannel();
        await using var gone = new HostileChannel();                   // it answers 404 to everything, and at once
        channel.Release(1, a.Bytes, Keeper(1), worlds: OneWorld);
        var template = PlayedStore("fault-template", channel, a);
        channel.Release(2, b.Bytes, Keeper(2), worlds: OneWorld);
        await Sweep("fault-update", template, "sab", "khfd", (store, fault) => RunFaulty(fault, store, channel.At), async (store, _) => {
            var offline = store + "-offline";
            CopyStore(store, offline);
            try {
                await LaunchAfter(offline, gone.At, "release 1|release 2");
            } catch (LawFailure e) {
                throw new LawFailure($"with no channel: {e.Message}");
            } finally {
                Directory.Delete(offline, true);
            }
            // A fault before the trial costs nothing: the next launch makes the update. One in the trial may cost the release (it is not tried twice).
            await LaunchAfter(store, channel.At, Path.GetFileName(store)[0] == 'a' ? "release 2" : "release 1|release 2");
        });
    }

    /// <summary>
    /// A world played, ended and resumed a hundred times, with a kill, a failing or full disk at a step drawn at random, its newest checkpoint or
    /// its snapshot damaged, both checkpoints damaged, or the newest held by another program. The tick the record names goes on by one in a run
    /// that went well, stays in one that failed, and is never behind but where the run said that a checkpoint was refused.
    /// </summary>
    [Law("stub/world-hundred", Slow = true)]
    public static void WorldHundred() => WorldHundredAsync().GetAwaiter().GetResult();

    static async Task WorldHundredAsync() {
        var (_, a, _) = Faulty.Value;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, Keeper(1), worlds: OneWorld);
        var store = PlayedStore("world-hundred", channel, a);
        string Object(Digest d) => Path.Combine(store, "objects", Hex(d));
        InstalledCheckpoint Line() => RecordOf(store).Checkpoints.Single();
        ulong Tick(Digest d) => Checkpoint.Decode(File.ReadAllBytes(Object(d))).Tick;
        Digest Snapshot(Digest d) => Checkpoint.Decode(File.ReadAllBytes(Object(d))).Snapshot;
        var random = new Random(2026_12_19);
        var happened = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var first = Tick(Line().Checkpoint);
        for (var run = 0; run < 100; run++) {
            var line = Line();
            var tick = Tick(line.Checkpoint);
            var older = line.Older.IsZero ? 0 : Tick(line.Older);
            var saved = new Dictionary<string, byte[]>();
            void Damage(Digest d) {
                var bytes = File.ReadAllBytes(Object(d));
                saved[Object(d)] = bytes;
                if (random.Next(2) == 0) {
                    File.Delete(Object(d));
                } else {
                    File.WriteAllBytes(Object(d), bytes[..^1]);
                }
            }
            var what = random.Next(8) switch { 0 => "killed", 1 => "half", 2 => "refused", 3 => "full", 4 => "newer damaged", 5 when older > 0 => "both damaged", 6 when Windows => "held", _ => "well" };
            var fault = "none";
            FileStream? held = null;
            switch (what) {
                case "killed" or "half" or "refused" or "full":
                    fault = $"a{what switch { "killed" => 'k', "half" => 'h', "refused" => 'f', _ => 'd' }}{random.Next(1, 24)}";
                    break;
                case "newer damaged":
                    Damage(random.Next(2) == 0 ? line.Checkpoint : Snapshot(line.Checkpoint));
                    break;
                case "both damaged":
                    Damage(line.Checkpoint);
                    Damage(line.Older);
                    break;
                case "held":
                    held = Hold(Object(line.Checkpoint), FileShare.None);
                    break;
            }
            Ran ran;
            using (held) {
                ran = await RunFaulty(fault, store, channel.At);
            }
            happened[what] = happened.GetValueOrDefault(what) + 1;
            var now = Line();
            var told = $"run {run}, {what} {fault}, at tick {tick} after {older}: {ran.Output.TrimEnd().Replace("\n", " | ", StringComparison.Ordinal)}";
            switch (what) {
                case "well":
                    Assert.Equal((tick + 1, line.Checkpoint, line.Aside), (Tick(now.Checkpoint), now.Older, now.Aside), told);
                    break;
                case "newer damaged" when older > 0:
                    Assert.True(ran.Output.Contains("a checkpoint is refused", StringComparison.Ordinal), $"the log owns up to it: {told}");
                    // A keeper that comes to the very save that was damaged has mended it, and what was aside stays.
                    var mended = now.Checkpoint == line.Checkpoint;
                    Assert.Equal((older + 1, line.Older, mended ? line.Aside : line.Checkpoint), (Tick(now.Checkpoint), now.Older, now.Aside), told);
                    Assert.Equal(!line.Aside.IsZero && !mended, ran.Output.Contains("set aside earlier", StringComparison.Ordinal), $"the one that was aside is named as it leaves: {told}");
                    break;
                case "newer damaged" or "both damaged" or "held":
                    Assert.Equal(line, now, told);
                    Assert.True(ran.Output.Contains(what == "held" ? "the checkpoint is busy" : "the world does not start", StringComparison.Ordinal), $"the log says why: {told}");
                    break;
                default:
                    Assert.True(now == line || (now.Older == line.Checkpoint && Tick(now.Checkpoint) == tick + 1), $"the line as it was, or the next: {told}");
                    break;
            }
            if (what is "both damaged" || now == line) {                // the player restores them, as a backup would
                foreach (var (path, bytes) in saved) {
                    File.WriteAllBytes(path, bytes);
                }
            }
        }
        Console.WriteLine($"world-hundred: from tick {first} to {Tick(Line().Checkpoint)}; {string.Join(", ", happened.Select(h => $"{h.Key} {h.Value}"))}");
        Assert.True(happened.Count >= (Windows ? 8 : 7), "every kind of failure was drawn");
    }

    /// <summary>
    /// The wall clock wrong by years, as a dead battery or a user leaves it: back to 1970 an update goes on, for nothing but a certificate's end
    /// is asked of it; past that end the head is refused (REL13) and the installed release runs, and once the clock is right the update is made.
    /// </summary>
    [Law("stub/wrong-clock", Slow = true)]
    public static void WrongClock() => WrongClockAsync().GetAwaiter().GetResult();

    static async Task WrongClockAsync() {
        var (_, a, _) = Faulty.Value;
        foreach (var (what, clock, updates) in new[] { ("the first second of 1970", "1", true), ("2100", "4102444800", false) }) {
            await using var channel = new HostileChannel();
            channel.Release(1, a.Bytes, ReadyThen(1));
            var store = StoreAt("clock", channel, a);
            var second = channel.Release(2, a.Bytes, ReadyThen(2));
            var accepted = $"accepted head 2 {second.Name}\nrelease 2\n";
            Says(await RunFaulty("*c" + clock, store), 0, updates ? accepted : "refused REL13; running the installed release\nrelease 1\n", what);
            Says(await RunFaulty("none", store), 0, updates ? "release 2\n" : accepted, $"{what}, then the right time");
        }
    }

    /// <summary>
    /// A disk that stays full, from the first write or the third, in each state an update leaves the record in: the launch runs a release all
    /// the same, the player's world and checkpoint stay, and the launch after space is made goes on from there.
    /// </summary>
    [Law("stub/fault-full-disk", Slow = true)]
    public static void FaultFullDisk() => FaultFullDiskAsync().GetAwaiter().GetResult();

    static async Task FaultFullDiskAsync() {
        var (_, a, b) = Faulty.Value;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, Keeper(1), worlds: OneWorld);
        var template = PlayedStore("full-template", channel, a);
        var one = RecordOf(template);
        var second = channel.Release(2, b.Bytes, Keeper(2), worlds: OneWorld);
        foreach (var bytes in channel.Objects) {
            Put(template, bytes);
        }
        PutStub(template, b);
        var tried = one with { Trial = Digest.Of(b.Bytes), Tried = (second.Name, 2) };
        foreach (var (state, record) in new[] { ("an update to make", one), ("a trial to make", tried), ("a trial to roll back", tried with { Attempts = 2 }), ("release 2 installed", tried.Healthy()) }) {
            foreach (var from in new[] { 1, 3 }) {
                var store = Path.Combine(Fresh("full-disk"), "store");
                CopyStore(template, store);
                File.WriteAllText(Path.Combine(store, "install"), record.Text);
                var ran = await RunFaulty($"*d{from}", store, channel.At);
                Assert.True(ran.Exit == 0 && ran.Output.Split('\n').Any(l => l is "release 1" or "release 2"), $"{state}, full from write {from}: a release runs; exit {ran.Exit}: {ran.Output}");
                await LaunchAfter(store, channel.At, "release 1|release 2");
            }
        }
    }

    /// <summary>The first install killed, or refused by the disk, at any step: started again, it installs; and where the record was written before the stub was placed, a plain launch runs.</summary>
    [Law("stub/fault-install", Slow = true, Within = 180)]   // some 280 failed installs, each made again
    public static void FaultInstall() => FaultInstallAsync().GetAwaiter().GetResult();

    static async Task FaultInstallAsync() {
        var (_, a, _) = Faulty.Value;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, ReadyThen(1));
        var template = Fresh("install-template");
        var half = 0;
        await Sweep("fault-install", template, "sa", "khfd", (store, fault) => RunFaulty(fault, "install", store, channel.At, "test", a.Hex), async (store, _) => {
            if (File.Exists(Path.Combine(store, "install"))) {
                Interlocked.Increment(ref half);
                var copy = store + "-launched";
                CopyStore(store, copy);
                var launched = await RunFaulty("none", copy);
                Assert.True(launched.Exit == 0 && launched.Output.EndsWith("release 1\n", StringComparison.Ordinal), $"a plain launch runs it; exit {launched.Exit}: {launched.Output}");
                Directory.Delete(copy, true);
            }
            var again = await RunFaulty("none", "install", store, channel.At, "test", a.Hex);
            Assert.True(again.Exit == 0, $"started again, it installs; exit {again.Exit}: {again.Output}");
            Says(await RunFaulty("none", store), 0, "release 1\n", "the launch after it");
            Assert.Equal(0, Directory.GetFiles(Path.Combine(store, "tmp")).Length, "files left in tmp");
        });
        Assert.True(half > 0, "some step left a record with no stub placed");
    }
}
