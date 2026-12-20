using System.Diagnostics;

namespace Puck.Laws;

/// <summary>Platform abstraction for driving and observing a node's window in <see cref="PlayedLaws"/>.</summary>
internal abstract class Screen : IDisposable {
    // Allow one played run at a time per machine so windows do not obscure each other.
    readonly Mutex turn = new(false, OperatingSystem.IsWindows() ? "puck-vnext-played" : @"Global\puck-vnext-played");

    protected Screen() {
        try {
            Assert.True(turn.WaitOne(TimeSpan.FromMinutes(2)), "timed out waiting 2 minutes for another played run to release the desktop");
        } catch (AbandonedMutexException) {
            // Prior owner exited abnormally; desktop is now free.
        }
    }

    public static Screen Here() => OperatingSystem.IsLinux() ? new LinuxScreen() : new ScreenWin();

    /// <summary>Gets the compiled node, modified if needed for platform stick input.</summary>
    public virtual Compiler.Compiled Node => MappedModules.Node.Value;
    /// <summary>Locates the window opened by <paramref name="node"/>; returns false until found.</summary>
    public abstract bool Find(Process node);
    /// <summary>Captures the window's current client pixels, or null if unavailable.</summary>
    public abstract Picture? Look();
    /// <summary>Holds the stick at (<paramref name="right"/>, <paramref name="down"/>), each in <c>-1..=1</c>.</summary>
    public abstract void Stick(double right, double down);
    /// <summary>Requests that the window close.</summary>
    public abstract void Close();
    /// <summary>Returns the OS display refresh counter, independent of the node's own pacing.</summary>
    public abstract uint Refreshes();
    public virtual void Dispose() {
        turn.ReleaseMutex();
        turn.Dispose();
    }
}
