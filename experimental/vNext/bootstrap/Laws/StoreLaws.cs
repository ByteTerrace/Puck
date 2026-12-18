using System.Diagnostics;
using Puck.Channel;
using Puck.Formats;

namespace Puck.Laws;

public static class StoreLaws {
    const string Workload = "channel/store-commit";

    [Law(Workload)]
    public static void Commit() {
        var dir = Path.Combine(AppContext.BaseDirectory, "channel", $"commit-{Guid.NewGuid():N}");
        try {
            WriteAndReopen(dir);
        } finally {
            if (Directory.Exists(dir)) {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    static void WriteAndReopen(string dir) {
        var store = new Store(dir);
        byte[] bytes = [1, 2, 3];
        Assert.Equal(PutResult.Stored, store.PutAsync(bytes).GetAwaiter().GetResult(), "object write");
        Assert.True(store.WriteRecord("heads/test", [1], true), "create a head");
        Assert.True(store.WriteRecord("heads/test", [2], true), "replace the head");
        Assert.True(store.WriteRecord("reports/test/1", [3], false), "append a report");
        var again = new Store(dir);
        Assert.Bytes(bytes, again.Read(Digest.Of(bytes)), "object after reopen");
        Assert.Bytes([2], again.ReadRecord("heads/test"), "head after reopen");
        Assert.Bytes([3], again.ReadRecord("reports/test/1"), "report after reopen");
    }

    [Law("channel/linux-directory-sync")]
    public static void DirectorySync() {
        if (!OperatingSystem.IsLinux()) {
            throw new LawFailure("not run: Linux directory fsync requires Linux");
        }
        // strace -y identifies the actual fd. Follow the async writer's threads, including
        // File.Move(overwrite: false), which can install the new name with link + unlink.
        var trace = Path.Combine(AppContext.BaseDirectory, "channel", "store.trace");
        Directory.CreateDirectory(Path.GetDirectoryName(trace)!);
        var host = Environment.ProcessPath!;
        var start = new ProcessStartInfo("strace", ["-f", "-y", "-s", "4096", "-e", "trace=fsync,rename,renameat,renameat2,link,linkat",
            "-o", trace, host]) { RedirectStandardOutput = true, UseShellExecute = false };
        if (Path.GetFileName(host) == "dotnet") {
            start.ArgumentList.Add(typeof(StoreLaws).Assembly.Location);
        }
        start.ArgumentList.Add(Workload);
        Process child;
        try {
            child = Process.Start(start)!;
        } catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 2) {
            throw new LawFailure("not run: install strace to observe directory fsync on Linux");
        }
        using (child) {
            var output = child.StandardOutput.ReadToEnd();
            child.WaitForExit();
            Assert.Equal(0, child.ExitCode, $"strace of {Workload}: {output}");
        }
        var calls = File.ReadLines(trace).Where(s => s.EndsWith("= 0", StringComparison.Ordinal)).ToArray();
        var at = 0;
        foreach (var file in new[] { "objects/" + Digest.Of([1, 2, 3]), "heads/test", "heads/test", "reports/test/1" }) {
            void Next(Func<string, bool> match, string step) {
                var i = Array.FindIndex(calls, at, line => match(line));
                Assert.True(i >= 0, $"missing {step} for {file} in {trace}");
                at = i + 1;
            }
            Next(s => s.Contains("fsync(") && Path.GetFileName(Path.GetDirectoryName(s)) == "tmp", "file fsync");
            Next(s => !s.Contains("fsync(") && s.Contains("/" + file + "\""), "installation");
            Next(s => s.Contains("fsync(") && s.Contains("/" + Path.GetDirectoryName(file) + ">)"), "destination directory fsync");
            Next(s => s.Contains("fsync(") && s.Contains("/tmp>)"), "temporary directory fsync");
        }
    }
}
