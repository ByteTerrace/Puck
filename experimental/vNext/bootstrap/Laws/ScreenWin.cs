using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>The one real run on Windows: the window's pixels from DWM, keys for a stick, and the kernel's count of refreshes.</summary>
sealed unsafe partial class ScreenWin : Screen {
    readonly Thread counting;
    uint refreshes;
    volatile bool stop;
    nint window;

    public ScreenWin() {
        var display = stackalloc byte[80];
        for (var n = 1; n < 16; n++) {
            new Span<byte>(display, 80).Clear();
            $@"\\.\DISPLAY{n}".CopyTo(new Span<char>(display, 32));
            if (D3DKMTOpenAdapterFromGdiDisplayName(display) == 0) {
                break;
            }
        }
        var (adapter, source) = (*(uint*)(display + 64), *(uint*)(display + 76));
        counting = new Thread(() => {
            var wait = stackalloc uint[3] { adapter, 0, source };
            while (!stop && adapter != 0 && D3DKMTWaitForVerticalBlankEvent(wait) == 0) {
                Interlocked.Increment(ref refreshes);
            }
            _ = D3DKMTCloseAdapter(&wait[0]);
        }) { Priority = ThreadPriority.Highest, IsBackground = true };
        counting.Start();
    }

    /// <summary>The node whose Win turns the arrow keys into a pad's left stick (Win/Driven.puck), for a machine with no pad. Keys reach no seat in a player's node.</summary>
    public override Compiler.Compiled Node => driven.Value;
    static readonly Lazy<Compiler.Compiled> driven = new(() => {
        const string Polled = "  poll_pads(os = os)\n", After = "  store(ptr, os + events, null)\n";
        var added = File.ReadAllText(Path.Combine(Paths.Root, "bootstrap", "Laws", "Win", "Driven.puck")).ReplaceLineEndings("\n");
        var sources = MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu").Select(s => !s.Path.EndsWith("win.puck", StringComparison.Ordinal) ? s
            : new Compiler.Source(s.Path, s.Text.Replace(Polled + After, Polled + "  driven(os = os, from = before)\n" + After, StringComparison.Ordinal) + "\n" + added));
        var node = new Compiler.Session().Compile([.. sources], true);
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        Assert.True(node.Modules["Win"].Image != MappedModules.Node.Value.Modules["Win"].Image, "the stick is in the law's Win");
        return node;
    });

    public override bool Find(Process started) {
        started.Refresh();
        window = started.MainWindowHandle;
        return window != 0;
    }

    public override Picture? Look() => Picture.OfWindow(window);

    /// <summary>Each arrow key as held or let go, posted to the window, so that no other program can meet it.</summary>
    public override void Stick(double right, double down) {
        foreach (var (key, held) in new[] { (0x25, right < 0), (0x26, down < 0), (0x27, right > 0), (0x28, down > 0) }) {
            _ = PostMessageW(window, held ? 0x100u : 0x101u, (nuint)key, held ? 1 : unchecked((nint)0xC0000001));
        }
    }

    public override void Close() => _ = PostMessageW(window, 0x10, 0, 0);

    public override uint Refreshes() => Volatile.Read(ref refreshes);

    public override void Dispose() {
        stop = true;
        counting.Join();
        base.Dispose();
    }

    [LibraryImport("user32")] private static partial int PostMessageW(nint window, uint message, nuint w, nint l);
    [LibraryImport("gdi32")] private static partial int D3DKMTOpenAdapterFromGdiDisplayName(byte* opened);
    [LibraryImport("gdi32")] private static partial int D3DKMTWaitForVerticalBlankEvent(uint* wait);
    [LibraryImport("gdi32")] private static partial int D3DKMTCloseAdapter(uint* adapter);
}
