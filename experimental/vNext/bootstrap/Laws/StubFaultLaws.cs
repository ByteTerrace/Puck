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
    /// <summary>The os module's calls that change the disk, and what each gives when the disk refuses it.</summary>
    static readonly (string Head, string Name, string Refused)[] Writes = [
        ("export fn open_new(path: ptr) -> u64 {", "create", "0"), ("export fn write(file: u64, bytes: ptr, count: u64) -> bool {", "write", "false"),
        ("export fn sync(file: u64) -> bool {", "sync", "false"), ("export fn rename(from: ptr, to: ptr, replace: bool) -> bool {", "rename", "false"),
        ("export fn remove(path: ptr) -> bool {", "remove", "false"), ("export fn make_dir(path: ptr) -> bool {", "mkdir", "false"),
    ];

    /// <summary>This machine's os module with a step before each of those calls. The process called <paramref name="who"/> obeys PUCK_FAULT=&lt;who&gt;&lt;mode&gt;&lt;step&gt;, and every one who *.</summary>
    static string FaultyOs(char who) {
        var text = File.ReadAllText(Path.Combine(Src, "stub", Windows ? "win" : "linux", "os.puck"));
        string Once(string from, string to) {
            Assert.Equal(2, text.Split(from).Length, $"'{from}' is in the os module once");
            return text.Replace(from, to, StringComparison.Ordinal);
        }
        foreach (var (head, name, refused) in Writes) {
            var half = name == "write" ? "\n  if fate == 3 {\n    halved(file, bytes, count / 2)\n    end_now()\n  }" : "";
            text = Once(head, $"{head}\n  let fate = step(\"{name}\", {(name is "create" or "write" or "mkdir" ? "true" : "false")}){half}\n  if fate == 1 {{ return {refused} }}\n ");
        }
        text = Once("export fn unix_seconds() -> u64 {", "export fn unix_seconds() -> u64 {\n  let told = told_clock()\n  if told != 0 { return told }\n ");
        // Independent of the write sweep, pause a replacement or refuse a particular reservation or child start.
        foreach (var (head, condition, action) in new[] {
            (Writes[3].Head, "replace and special(119)", "refuse() return false"),
            (Writes[3].Head, "replace and special(112)", "out(\"paused\\n\", 7) sleep_ms(3000)"),
            ("export fn reserve(bytes: u64) -> ptr {", "bytes == 1048576 and special(109)", "return null"),
            ("export fn run_program(path: ptr, arguments: ptr, n: u32) -> u64 {", "special(120)", "return 0x100000000"),
            ("export fn sync_dir(path: ptr) -> bool {", "special(121)", "var i: u64 = 0 while i < 1024 and load(u8, path + i) != 0 bound 1024 { i = i + 1 } out(path, i) out(\"\\n\", 1)"),
        }) {
            text = Once(head, $"{head}\n  if {condition} {{ {action} }}\n ");
        }
        var (foreign, body) = Windows
            ? ("foreign win64 \"kernel32.dll\" {\n  fn GetEnvironmentVariableA(name: ptr, buffer: ptr, size: u32) -> u32\n  fn TerminateProcess(process: ptr, code: u32) -> i32\n",
                "fn asked(buffer: ptr) -> u32 { return GetEnvironmentVariableA(\"PUCK_FAULT\", buffer, 64) }\nfn end_now() { TerminateProcess(GetCurrentProcess(), 77) }\nfn refuse() { SetLastError(112) }\nfn halved(file: u64, bytes: ptr, count: u64) { WriteFile(ptr(file), bytes, u32(min(count, 1048576)), stack(8), null) }\n")
            : ("foreign sysv \"libc.so.6\" {\n  fn sys_getenv(name: ptr) -> ptr as \"getenv\" version \"GLIBC_2.2.5\"\n",
                "fn asked(buffer: ptr) -> u32 {\n  let value = sys_getenv(\"PUCK_FAULT\")\n  if u64(value) == 0 { return 0 }\n  var n: u32 = 0\n  while n < 60 and load(u8, value + n) != 0 bound 60 {\n    store(u8, buffer + n, load(u8, value + n))\n    n = n + 1\n  }\n  return n\n}\nfn end_now() { sys_exit_now(77) }\nfn refuse() { store(i32, sys_errno(), 28) }\nfn halved(file: u64, bytes: ptr, count: u64) { sys_write(fd(file), bytes, count) }\n");
        text = Once(foreign[..(foreign.IndexOf('\n') + 1)], foreign);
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

    static string FaultyProgram(string name, string module, char who, IEnumerable<string> files, string rootSource = "") {
        var os = Path.Combine(Src, "stub", Windows ? "win" : "linux", "os.puck");
        var sources = files.Where(f => Path.GetFullPath(f) != Path.GetFullPath(os) && (rootSource.Length == 0 || Path.GetFileName(f) != "root.puck"))
            .Select(f => new Source(Path.GetRelativePath(Src, f).Replace('\\', '/'), File.ReadAllText(f))).Append(new Source("stub/os.puck", FaultyOs(who)));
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

    static readonly Shared<(string Selector, (string Hex, byte[] Bytes) A, (string Hex, byte[] Bytes) B)> Faulty = new("the programs whose disk fails", () => {
        var platform = Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux;
        (string, byte[]) Named(string path) => (Hex(Digest.Of(File.ReadAllBytes(path))), File.ReadAllBytes(path));
        return (FaultyProgram("selector", "Selector", 's', SelectorFiles), Named(FaultyProgram("stub-a", "Stub", 'a', StubFiles(platform))),
            Named(FaultyProgram("stub-b", "Stub", 'b', ReleaseFiles(platform), RootModule([.. Convert.FromHexString(Releases.Root), 2]))));
    }, 160);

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

    /// <summary>A node that calls itself healthy, keeps a checkpoint of the installed world, and says its release.</summary>
    static string Keeper(int k) => $$"""
          host.ready()
          let world = stack(32)
          {{string.Join("\n  ", Digest.Of(Encoding.ASCII.GetBytes(FaultWorld)).Bytes.ToArray().Select((b, i) => $"store(u8, world + {i}, {b})"))}}
          let digest = stack(32)
          if host.store("checkpoint of release {{k}}", 23, digest) == 0 { host.checkpoint(world, digest) }
          host.log("release {{k}}", 9)
          return 0
        """;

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
        Assert.True(File.Exists(Path.Combine(store, "objects", record.Checkpoints.Single().Checkpoint.ToString())), "the checkpoint the record names is kept");
        var left = Directory.Exists(Path.Combine(store, "tmp")) ? Directory.GetFiles(Path.Combine(store, "tmp")).Length : 0;
        Assert.Equal(0, left, "files left in tmp after the next launch");
        return record;
    }

    /// <summary>
    /// An update killed, or refused by the disk, at any step that writes: fetching an object, keeping it, staging the stub, replacing the
    /// record, the trial's promotion, a checkpoint. The next launch, with the channel or without it, runs a whole release, and the player's
    /// world and a checkpoint of it are there.
    /// </summary>
    [Law("stub/fault-update", Slow = true, Most = 160)]
    public static void FaultUpdate() => FaultUpdateAsync().GetAwaiter().GetResult();

    static async Task FaultUpdateAsync() {
        var (_, a, b) = Faulty.Value;
        await using var channel = new HostileChannel();
        await using var gone = new HostileChannel();                   // it answers 404 to everything, and at once
        channel.Release(1, a.Bytes, Keeper(1));
        var world = Digest.Of(Encoding.ASCII.GetBytes(FaultWorld));
        var checkpoint = Encoding.ASCII.GetBytes("checkpoint of release 0");
        var template = StoreAt("fault-template", channel, a, $"world slice {new string('0', 32)} {world}\ncheckpoint {world} {Digest.Of(checkpoint)}\n");
        Put(template, checkpoint);
        channel.Release(2, b.Bytes, Keeper(2));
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
    /// The wall clock wrong by years, as a dead battery or a user leaves it: back to 1970 an update goes on, for nothing but a certificate's end
    /// is asked of it; past that end the head is refused (REL13) and the installed release runs, and once the clock is right the update is made.
    /// </summary>
    [Law("stub/wrong-clock", Slow = true, Most = 160)]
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
    [Law("stub/fault-full-disk", Slow = true, Most = 160)]
    public static void FaultFullDisk() => FaultFullDiskAsync().GetAwaiter().GetResult();

    static async Task FaultFullDiskAsync() {
        var (_, a, b) = Faulty.Value;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, Keeper(1));
        var world = Digest.Of(Encoding.ASCII.GetBytes(FaultWorld));
        var checkpoint = Encoding.ASCII.GetBytes("checkpoint of release 0");
        var template = StoreAt("full-template", channel, a, $"world slice {new string('0', 32)} {world}\ncheckpoint {world} {Digest.Of(checkpoint)}\n");
        Put(template, checkpoint);
        var one = RecordOf(template);
        var second = channel.Release(2, b.Bytes, Keeper(2));
        foreach (var bytes in channel.Objects) {
            Put(template, bytes);
        }
        PutStub(template, b);
        var tried = one with { Trial = Digest.Of(b.Bytes), Tried = (second.Name, 2) };
        foreach (var (state, record) in new[] { ("an update to make", one), ("a trial to make", tried), ("a trial to roll back", tried with { Attempts = 1 }), ("release 2 installed", tried.Healthy()) }) {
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
    [Law("stub/fault-install", Slow = true, Most = 160)]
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
