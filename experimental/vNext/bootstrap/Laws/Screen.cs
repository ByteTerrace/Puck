using System.Diagnostics;

namespace Puck.Laws;

/// <summary>What the played run (<see cref="PlayedLaws"/>) does to a node's window and sees of it from outside: all of it that differs by system.</summary>
internal abstract class Screen : IDisposable {
    public static Screen Here() => OperatingSystem.IsLinux() ? new LinuxScreen() : throw new LawFailure("not run: no Screen is written for this system yet");

    /// <summary>The node, changed where this system's stick needs it.</summary>
    public virtual Compiler.Compiled Node => MappedModules.Node.Value;
    /// <summary>Finds the window of the node that was started; false while there is none.</summary>
    public abstract bool Find(Process node);
    /// <summary>What the window shows now.</summary>
    public abstract Picture? Look();
    /// <summary>Pushes the stick so far right and down, each -1 to 1, and holds it there.</summary>
    public abstract void Stick(double right, double down);
    /// <summary>Asks the window to close, as a person does.</summary>
    public abstract void Close();
    /// <summary>How often the display has refreshed, by the system's own count or event and not by what is judged.</summary>
    public abstract uint Refreshes();
    public abstract void Dispose();
}
