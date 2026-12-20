using System.Diagnostics;

namespace Puck.Laws;

/// <summary>Platform abstraction for driving and observing a node's window in <see cref="PlayedLaws"/>.</summary>
internal abstract class Screen : IDisposable {
    // Serialize played runs sharing the named mutex so their windows do not obscure each other.
    readonly Mutex turn = new(false, OperatingSystem.IsWindows() ? "puck-vnext-played" : @"Global\puck-vnext-played");

    protected Screen() {
        try {
            Assert.True(turn.WaitOne(TimeSpan.FromMinutes(2)), "timed out waiting 2 minutes for another played run to release the desktop");
        } catch (AbandonedMutexException) {
            // WaitOne acquired the abandoned mutex.
        }
    }

    public static Screen Here() => OperatingSystem.IsLinux() ? new LinuxScreen() : new ScreenWin();

    /// <summary>Gets the compiled node, modified if needed for platform stick input.</summary>
    public virtual Compiler.Compiled Node => MappedModules.Node.Value;
    /// <summary>Locates the window opened by <paramref name="node"/>; returns false until found.</summary>
    public abstract bool Find(Process node);
    /// <summary>Captures the window's current client pixels, or null if unavailable.</summary>
    public abstract Picture? Look();
    /// <summary>Requests stick axes in <c>-1..=1</c>. Windows uses only their signs.</summary>
    public abstract void Stick(double right, double down);
    /// <summary>Requests that the window close.</summary>
    public abstract void Close();
    /// <summary>Returns a count independent of the node, from DRM on Linux or observed vblank events on Windows.</summary>
    public abstract uint Refreshes();
    public virtual void Dispose() {
        turn.ReleaseMutex();
        turn.Dispose();
    }
}
