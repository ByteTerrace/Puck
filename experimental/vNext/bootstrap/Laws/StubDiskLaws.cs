using System.Diagnostics;
using System.Text;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>The updater on real disks that Linux lets a law have: a child runs in a mount namespace of its own (unshare), where it may mount a small tmpfs.</summary>
public static partial class StubLaws {
    const string DiskVariable = "PUCK_LAWS_DISK";

    /// <summary>
    /// A disk that is full in truth, not by a seam: an update that fits to a given byte runs out of space inside an object, the staged stub or the
    /// record, and the launch runs the installed release; with space made, the next makes the update. And a disk mounted noexec is named as
    /// the reason why no stub starts.
    /// </summary>
    [Law("stub/real-disk", Slow = true)]
    public static void RealDisk() {
        if (!OperatingSystem.IsLinux()) {
            throw new LawFailure("not run: a mount namespace is Linux's");
        }
        using (var probe = Process.Start(new ProcessStartInfo("unshare", ["-rm", "true"]) { RedirectStandardError = true, UseShellExecute = false })!) {
            probe.WaitForExit();
            if (probe.ExitCode != 0) {
                throw new LawFailure("not run: this system gives a user no mount namespace");
            }
        }
        var child = ChildRun.Of(ChildRun.Only("planted/disk"), start => start.Environment[DiskVariable] = "1", ["unshare", "-rm"]);
        foreach (var line in child.Lines.Where(l => l.StartsWith("real-disk: ", StringComparison.Ordinal))) {
            Console.WriteLine(line);
        }
        Assert.True(child.Held(1), $"{child.Summary} {string.Join(" | ", child.Failures)}");
    }

    /// <summary>
    /// A disk whose file system knows no rename that refuses to replace, as NFS, WSL's view of a Windows disk and some of FUSE's answer
    /// renameat2's flag with EINVAL: the store keeps an object there all the same, once and again, and mends a damaged one.
    /// </summary>
    [Law("stub/plain-rename", Slow = true, Most = 96)]  // programs with a seam compiled
    public static void PlainRename() {
        if (!OperatingSystem.IsLinux()) {
            throw new LawFailure("not run: renameat2 is Linux's");
        }
        const string exclusive = "  return sys_renameat2(-100, from, -100, to, 1) == 0\n";
        var os = File.ReadAllText(Path.Combine(Src, "stub", "linux", "os.puck"));
        Assert.Equal(2, os.Split(exclusive).Length, "the rename that refuses to replace is in the os module once");
        var stub = FaultyProgram("plain", "Stub", '-', StubFiles(ExecutablePlatform.Linux), system: os.Replace(exclusive, "  store(i32, sys_errno(), 22)\n  return false\n", StringComparison.Ordinal));
        var store = Path.Combine(Fresh("plain-rename"), "store");
        var file = Path.Combine(Fresh("plain-rename-file"), "file");
        var bytes = Encoding.ASCII.GetBytes("an object");
        File.WriteAllBytes(file, bytes);
        var kept = Path.Combine(store, "objects", Hex(Digest.Of(bytes)));
        foreach (var what in new[] { "a new object", "one it has", "one that is damaged" }) {
            if (what == "one that is damaged") {
                File.WriteAllText(kept, "something else");
            }
            var ran = RunExe(stub, "put", store, file);
            Assert.True(ran.Exit == 0 && File.Exists(kept) && File.ReadAllBytes(kept).AsSpan().SequenceEqual(bytes), $"{what} is kept; exit {ran.Exit}: {ran.Output}");
            Assert.Equal(0, Directory.GetFiles(Path.Combine(store, "tmp")).Length, "files left in tmp");
        }
    }

    /// <summary>
    /// A file system that has no fsync for a directory says so with EINVAL, and that counts as done (spec/channel.md §4): an update is made, and
    /// each program that meets it says one line. Any other answer fails the write, and so does EINVAL for a file's own fsync.
    /// </summary>
    [Law("stub/directory-sync", Slow = true, Most = 112, Keeps = 32)]  // a stub compiled for each answer
    public static void DirectorySync() => DirectorySyncAsync().GetAwaiter().GetResult();

    static async Task DirectorySyncAsync() {
        if (!OperatingSystem.IsLinux()) {
            throw new LawFailure("not run: Windows makes a rename durable without its directory");
        }
        var os = File.ReadAllText(Path.Combine(Src, "stub", "linux", "os.puck"));
        const string directory = "sys_fsync(directory) == 0", file = "sys_fsync(fd(file)) == 0";
        foreach (var (what, call, code, made) in new[] { ("EINVAL for a directory", directory, 22, true), ("EIO for a directory", directory, 5, false), ("ENOSPC for a directory", directory, 28, false), ("EINVAL for a file", file, 22, false) }) {
            Assert.Equal(2, os.Split(call).Length, $"'{call}' is in the os module once");
            var system = os.Replace(call, "failing() == 0", StringComparison.Ordinal) + $"\n\nfn failing() -> i32 {{\n  store(i32, sys_errno(), {code})\n  return -1\n}}\n";
            (string Hex, byte[] Bytes) Stub(string name) {
                var bytes = File.ReadAllBytes(FaultyProgram(name, "Stub", '-', StubFiles(ExecutablePlatform.Linux), system: system));
                return (Hex(Digest.Of(bytes)), bytes);
            }
            var a = Stub("unsynced");
            await using var channel = new HostileChannel();
            channel.Release(1, a.Bytes);
            var store = StoreAt("directory-sync", channel, a);
            var second = channel.Release(2, a.Bytes);
            var ran = await Task.Run(() => RunExe(StubFile(store, a.Hex), "run", store));
            const string said = "the store's file system cannot sync a directory (EINVAL), so a power cut may undo its last writes\n";
            if (made) {
                Says(ran, 0, $"{said}accepted head 2 {second.Name}\nrelease 2\n", what);
            } else {
                Assert.True(ran.Exit == 0 && ran.Output.StartsWith("refused: the store could not keep an object", StringComparison.Ordinal) && ran.Output.Contains($"OS error {code})", StringComparison.Ordinal) && ran.Output.EndsWith("release 1\n", StringComparison.Ordinal), $"{what} fails the write; exit {ran.Exit}: {ran.Output}");
            }
        }
    }

    /// <summary>
    /// A file system without flock says so (ENOLCK, ENOSYS or EOPNOTSUPP), and the lock counts as held (spec/release.md §4): the update is made and
    /// tried, the world is played on and its checkpoint kept, and each program says one line. What another program is writing under tmp stays,
    /// for there nobody can know to be alone. A lock refused for any other reason still costs the write.
    /// </summary>
    [Law("stub/no-flock", Slow = true, Most = 112, Keeps = 32)]  // fifteen programs compiled, three for each answer
    public static void NoFlock() => NoFlockAsync().GetAwaiter().GetResult();

    static async Task NoFlockAsync() {
        if (!OperatingSystem.IsLinux()) {
            throw new LawFailure("not run: flock is Linux's");
        }
        var os = File.ReadAllText(Path.Combine(Src, "stub", "linux", "os.puck"));
        const string call = "sys_flock(file, operation) == 0", line = "the store's file system has no locks, so two copies of the game must not run from it at once";
        Assert.Equal(2, os.Split(call).Length, $"'{call}' is in the os module once");
        foreach (var (what, code, plays) in new[] { ("ENOLCK", 37, true), ("ENOSYS", 38, true), ("EOPNOTSUPP", 95, true), ("EACCES", 13, false), ("EIO", 5, false) }) {
            var system = os.Replace(call, "failing() == 0", StringComparison.Ordinal) + $"\n\nfn failing() -> i32 {{\n  store(i32, sys_errno(), {code})\n  return -1\n}}\n";
            (string Hex, byte[] Bytes) Named(string path) => (Hex(Digest.Of(File.ReadAllBytes(path))), File.ReadAllBytes(path));
            var selector = FaultyProgram("lockless-selector", "Selector", '-', SelectorFiles, system: system);
            var a = Named(FaultyProgram("lockless-a", "Stub", '-', StubFiles(ExecutablePlatform.Linux), system: system));
            var b = Named(FaultyProgram("lockless-b", "Stub", '-', ReleaseFiles(ExecutablePlatform.Linux), RootModule([.. Convert.FromHexString(Releases.Root), 2]), system));
            await using var channel = new HostileChannel();
            channel.Release(1, a.Bytes, Keeper(1), worlds: OneWorld);
            var store = PlayedStore("no-flock", channel, a);
            channel.Release(2, b.Bytes, Keeper(2), worlds: OneWorld);
            var writing = Path.Combine(Directory.CreateDirectory(Path.Combine(store, "tmp")).FullName, "puck-" + new string('a', 32));
            File.WriteAllText(writing, "what another program is writing");
            var before = RecordOf(store).Text;
            var ran = await Task.Run(() => RunExe(selector, store));
            var said = ran.Output.Split('\n').Count(l => l == line);
            Assert.True(File.Exists(writing), $"{what}: another program's temporary file stays");
            if (plays) {
                Assert.True(ran.Exit == 0 && ran.Output.Split('\n').Contains("release 2"), $"{what}: the update is made and tried; exit {ran.Exit}: {ran.Output}");
                Assert.Equal((b.Hex, 6ul), (Hex(RecordOf(store).Active), KeptTick(store)), $"{what}: the trial is kept, and the tick played");
                Assert.Equal(3, said, $"{what}: the selector and the two stubs say it once each: {ran.Output}");
            } else {
                Assert.True(ran.Exit == 0 && ran.Output.Split('\n').Contains("release 1") && RecordOf(store).Text == before && said == 0, $"{what}: the installed release plays, and nothing is written without the lock; exit {ran.Exit}: {ran.Output}");
            }
        }
    }

    /// <summary>
    /// Where no lock can say that nobody else is in the store, a launch takes from tmp only what is the updater's by name and was last written more
    /// than a day ago, by the file system's clock and not the machine's (spec/channel.md §4): what a live writer has there is younger.
    /// </summary>
    [Law("stub/lockless-sweep", Slow = true)]
    public static void LocklessSweep() {
        if (!OperatingSystem.IsLinux()) {
            throw new LawFailure("not run: flock is Linux's");
        }
        var os = File.ReadAllText(Path.Combine(Src, "stub", "linux", "os.puck"));
        const string flock = "sys_flock(file, operation) == 0", time = "load(u64, status + 88)";
        Assert.Equal(2, os.Split(flock).Length, $"'{flock}' is in the os module once");
        Assert.Equal(2, os.Split(time).Length, $"'{time}' is in the os module once");
        // The second file system's clock is ten years behind the machine's.
        foreach (var (what, clock) in new[] { ("the machine's clock", time), ("a server's clock", $"wrap({time} - 315360000)") }) {
            var system = os.Replace(flock, "failing() == 0", StringComparison.Ordinal).Replace(time, clock, StringComparison.Ordinal) + "\n\nfn failing() -> i32 {\n  store(i32, sys_errno(), 37)\n  return -1\n}\n";
            var selector = FaultyProgram("sweeping-selector", "Selector", '-', SelectorFiles, system: system);
            var store = Fresh("lockless-sweep");
            var tmp = Directory.CreateDirectory(Path.Combine(store, "tmp")).FullName;
            string Made(string name, double hours) {
                var path = Path.Combine(tmp, name);
                File.WriteAllText(path, name);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-hours));
                return name;
            }
            string Ours(char digit, int digits) => "puck-" + new string(digit, digits);
            string[] stay = [Made(Ours('a', 32), 0), Made(Ours('b', 32), 23), Made(Ours('c', 64), 23), Made("player.txt", 48), Made("puck-notes", 24 * 400)];
            _ = Made(Ours('d', 32), 48);
            _ = Made(Ours('e', 64), 25);
            var ran = RunExe(selector, store);
            Assert.Equal(string.Join(' ', stay.Order(StringComparer.Ordinal)), string.Join(' ', Directory.GetFiles(tmp).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)),
                $"by {what}, what is ours and older than a day goes and nothing else; it said {ran.Output}");
        }
    }

    [LawSource]
    static IEnumerable<Law> PlantedDisk() {
        if (Environment.GetEnvironmentVariable(DiskVariable) == "1") {
            yield return new("planted/disk", () => DiskAsync().GetAwaiter().GetResult());
        }
    }

    static async Task DiskAsync() {
        static void Mount(params string[] args) {
            using var p = Process.Start(new ProcessStartInfo("mount", args) { UseShellExecute = false })!;
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode, $"mount {string.Join(' ', args)}");
        }
        var (_, a, b) = Faulty.Value;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, ReadyThen(1));
        var template = StoreAt("disk-template", channel, a);
        var second = channel.Release(2, b.Bytes, ReadyThen(2));
        static long Pages(string directory) => Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories).Sum(f => File.Exists(f) ? (new FileInfo(f).Length + 4095) / 4096 : 0);
        var (held, all) = (Pages(template), 0L);
        var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        // From no room at all to room enough, a step of three pages at a time: the update takes the new stub twice and a few small files.
        for (var spare = 0L; ; spare += 3) {
            var disk = Fresh($"disk-{spare}");
            Mount("-t", "tmpfs", "-o", $"size={(held + spare) * 4}k", "tmpfs", disk);
            var store = Path.Combine(disk, "store");
            CopyStore(template, store);
            var ran = await RunFaulty("none", store);
            var runs = ran.Output.Split('\n').LastOrDefault(l => l is "release 1" or "release 2");   // the promoter's line may come after it
            Assert.True(ran.Exit == 0 && runs is not null, $"{spare} spare pages: a release runs; exit {ran.Exit}: {ran.Output}");
            var said = ran.Output.Split('\n')[0];
            outcomes[said.Split(" (")[0].Split(" 2 ")[0]] = outcomes.GetValueOrDefault(said.Split(" (")[0].Split(" 2 ")[0]) + 1;
            Assert.True(!ran.Output.Contains("the channel gave", StringComparison.Ordinal), $"{spare} spare pages: the channel gave everything, and the disk is what is full: {ran.Output}");
            Mount("-t", "tmpfs", "-o", "remount,size=64m", "tmpfs", disk);   // by its type: the uid mount(8) would else give back is not this namespace's
            var after = await RunFaulty("none", store);
            Assert.True(after.Exit == 0 && after.Output.Split('\n').Contains("release 2"), $"{spare} spare pages, then space: the update is made; the first launch said {ran.Output.Replace("\n", " | ", StringComparison.Ordinal)}, and this one, exit {after.Exit}: {after.Output}");
            foreach (var file in Directory.GetFiles(Path.Combine(store, "objects"))) {
                Assert.Equal(Path.GetFileName(file), Hex(Digest.Of(File.ReadAllBytes(file))), "an object's bytes hash to its name");
            }
            if (runs == "release 2") {
                all = spare;
                break;
            }
            Assert.True(spare < 1000, "the update fits in the end");
        }
        Console.WriteLine($"real-disk: the update fits from {all} spare pages; below that the launches said {string.Join("; ", outcomes.Select(o => $"{o.Key} ({o.Value})"))}");
        var locked = Fresh("noexec");
        Mount("-t", "tmpfs", "-o", "size=64m,noexec", "tmpfs", locked);
        CopyStore(template, Path.Combine(locked, "store"));
        var none = await RunFaulty("none", Path.Combine(locked, "store"), "127.0.0.1:1");
        Says(none, 255, $"could not start stub {StubFile(Path.Combine(locked, "store"), a.Hex)}; its disk may be mounted noexec, or keep no program's mode\n", "a store on a disk mounted noexec");
    }
}
