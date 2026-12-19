using System.Collections.Concurrent;
using System.Diagnostics;

namespace Puck.Laws;

/// <summary>Where the laws write: one directory of the checkout, and nowhere beside it.</summary>
public static class ScratchLaws {
    /// <summary>The laws that write programs, images, stores and files, by every road there is: this process, puckc's, the stub's, the channel's and spirv-val's.</summary>
    static readonly string[] Writers = ["pe/", "elf/", "products/", "serve/", "channel/", "spirv/shape", "front/fix-json", "front/read-bound", "link/", "stub/links", "stub/step1", "stub/cas", "node/serve", "node/ready", "node/refusals"];

    /// <summary>The longest path below out/laws. The root of a checkout takes about a hundred characters before it, and Windows' plain file calls take 259.</summary>
    const int Longest = 150;

    /// <summary>
    /// A run of those laws, as a child with a temporary directory of its own, makes nothing in that directory, and in the checkout only its
    /// own directory under out/laws, which is gone when it ends. So a machine that lets its virus scanner pass over the checkout has passed
    /// over every program the laws make, and none lies about in the machine's own temporary directory.
    /// </summary>
    [Law("runner/writes-in-one-place", Slow = true)]
    public static void OnePlace() {
        var temporary = Scratch.Fresh("elsewhere");
        var seen = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var lost = false;
        FileSystemWatcher Watch(string directory, string called) {
            var w = new FileSystemWatcher(directory) { IncludeSubdirectories = true, InternalBufferSize = 64 << 10, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
            void Saw(string name) => seen.TryAdd($"{called}/{name.Replace('\\', '/')}", 0);
            w.Created += (_, e) => Saw(e.Name!);
            w.Renamed += (_, e) => Saw(e.Name!);
            w.Error += (_, _) => lost = true;
            w.EnableRaisingEvents = true;
            return w;
        }
        var start = new ProcessStartInfo("dotnet", [typeof(ScratchLaws).Assembly.Location, .. Writers]) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var name in new[] { "TMP", "TEMP", "TMPDIR" }) {
            start.Environment[name] = temporary;
        }
        start.Environment["DOTNET_EnableDiagnostics"] = "0";  // the runtime's own pipes, which it makes on Linux before any code of ours
        string said, its;
        using (Watch(temporary, "the temporary directory"))
        using (Watch(Paths.Root, "the checkout")) {
            using var p = Process.Start(start)!;
            its = $"the checkout/out/laws/{(OperatingSystem.IsWindows() ? 'w' : 'l')}{p.Id:x}";
            said = p.StandardOutput.ReadToEnd();
            Assert.True(p.WaitForExit(60_000), "the child run ends");
            Thread.Sleep(200);  // what the system has still to tell
        }
        var failed = said.Split('\n').Where(l => l.StartsWith("FAIL", StringComparison.Ordinal)).ToList();
        Assert.True(failed.Count == 0 && said.Contains("laws hold", StringComparison.Ordinal), $"the child's laws hold: {string.Join(" | ", failed.Take(3))}");
        // Other runs of this checkout, this one among them, write in theirs.
        var here = seen.Keys.Where(k => k.StartsWith(its + "/", StringComparison.Ordinal)).ToList();
        var astray = seen.Keys.Where(k => !k.StartsWith("the checkout/out/laws", StringComparison.Ordinal) && k != "the checkout/out").Order(StringComparer.Ordinal).ToList();
        Assert.True(astray.Count == 0, $"{astray.Count} files and directories made outside out/laws: {string.Join(", ", astray.Select(Top).Distinct().Take(20))}");
        Assert.True(!lost && here.Count > 50, $"every file made was seen: {here.Count} in {its}{(lost ? ", and some were lost" : "")}");
        Assert.True(!Directory.Exists(Path.Combine(Paths.Root, its["the checkout/".Length..])), $"{its} is gone when the run ends");
        var longest = here.MaxBy(k => k.Length)!["the checkout/out/laws/".Length..];
        Assert.True(longest.Length <= Longest, $"the longest path, {longest.Length} characters, is at most {Longest}: {longest}");
        Console.WriteLine($"one-place: {here.Count} files and directories, the longest path {longest.Length} characters: {longest}");
    }

    /// <summary>The first names of a path, without what makes each run's its own.</summary>
    static string Top(string path) => System.Text.RegularExpressions.Regex.Replace(string.Join('/', path.Split('/').Take(4)), @"[0-9a-f]{32}|[0-9]{3,}|[a-z0-9]{8}\.[a-z0-9]{3}$|tmp[a-z0-9]{6}\.tmp$|-[A-Za-z0-9]{6}$", "*");
}
