using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

public static partial class StubLaws {
    [DllImport("user32.dll")]
    static extern nint SendMessageTimeoutW(nint hwnd, uint message, nuint w, nint l, uint flags, uint ms, out nuint result);

    [DllImport("user32.dll")]
    static extern int SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    // The installed, offline launch of node/stub-program. Keep its real HWND alive for a frame report,
    // and close it as a user does. A pump on another thread cannot answer even WM_GETTEXTLENGTH.
    [Law("os-win/scheduler", Slow = true, Most = 128)]  // the node, the stub and the slice compiled
    public static void SchedulerWindow() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Win32 desktop required");
        }
        var node = MappedModules.Node.Value;
        var slice = Slices.First;
        var plan = node.Worlds.Single(w => w.World == "Windows").Plan;
        var world = slice.Worlds.Single().Plan;
        using var store = new StoreDirectory();
        store.Put(node.Products.Concat(slice.Products));
        var release = new Manifest("test", 1, default, new[] { new Role("linux", default, 0), new Role("win", default, 0) },
            new[] { new Role("win", plan.Hash, (ulong)plan.Encode().Length) },
            new[] { new Role("slice", world.Hash, (ulong)world.Encode().Length) }, Seq<Product>.Empty, default, P384Signature.PlaceholderHex);
        var id = store.Put(Encoding.ASCII.GetBytes(release.Text));
        var install = new InstallRecord("test", Digest.Of("active"u8), default, default, 0, id, 1, Seq<InstalledWorld>.Empty);
        File.WriteAllText(Path.Combine(store.Path, "install"), install.Text);
        using var turn = Desktop.Turn();
        using var p = Start("run", store.Path);
        try {
            var report = Task.Run(async () => {
                while (await p.StandardOutput.ReadLineAsync() is { } line) {
                    Console.WriteLine(line);
                    if (line.StartsWith("frames: 300 ", StringComparison.Ordinal)) { return line; }
                }
                return "";
            });
            Assert.True(SpinWait.SpinUntil(() => {
                p.Refresh();
                return p.HasExited || p.MainWindowHandle != 0;
            }, 10_000) && !p.HasExited, "the Scheduler opened a visible window");
            var hwnd = p.MainWindowHandle;
            Assert.True(SendMessageTimeoutW(hwnd, 14, 0, 0, 2, 3000, out var length) != 0 && length == 4,
                "the window owner pumps its message queue");
            Assert.True(SetWindowPos(hwnd, -1, 100, 100, 960, 540, 0x40) != 0, "resize the Scheduler window");
            Assert.True(report.Wait(20_000) && report.Result.Contains("shown tick ", StringComparison.Ordinal),
                "the frame thread presented the running slice");
            Assert.True(p.CloseMainWindow() && p.WaitForExit(5000), "WM_CLOSE ends the windowed node");
            Assert.Equal(0, p.ExitCode, "clean window shutdown");
        } finally {
            if (!p.HasExited) {
                p.Kill(true);
                p.WaitForExit(10_000);
            }
        }
    }
}
