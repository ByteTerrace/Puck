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
    [Law("stub/real-disk", Alone = true, Slow = true)]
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
    /// A disk that has no locks, says it has and keeps nobody out, or cannot sync a directory: the player is told to move the game, and nothing is written.
    /// </summary>
    [Law("stub/odd-disk", Slow = true)]
    public static void OddDisk() {
        foreach (var (what, call, instead) in Windows
            ? new[] { ("locks that keep nobody out", "handle(CreateFileA(path, 0xC0000000, 0, null, 4", "handle(CreateFileA(path, 0xC0000000, 7, null, 4") }
            : [("locks that keep nobody out", "sys_flock(file, operation) == 0", "file >= 0"), ("no locks", "sys_flock(file, operation) == 0", "failing(37)"), ("no sync of a directory", "sys_fsync(directory) == 0", "failing(22)")]) {
            var system = Once(OsText, call, instead) + "\n\nfn failing(code: i32) -> bool {\n  SETS\n  return false\n}\n".Replace("SETS", Windows ? "" : "store(i32, sys_errno(), code)", StringComparison.Ordinal);
            var store = Fresh("odd-disk");
            File.WriteAllText(Path.Combine(store, "install"), "as it was");
            var ran = RunExe(FaultyProgram("odd", "Selector", '-', SelectorFiles, system: system), store);
            Assert.True(ran.Exit == 1 && ran.Output.StartsWith("This disk cannot hold the game: ", StringComparison.Ordinal), $"{what}: exit {ran.Exit}: {ran.Output}");
            Assert.Equal("install", string.Join(' ', Directory.GetFileSystemEntries(store).Select(Path.GetFileName)), $"{what}: nothing is written");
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
