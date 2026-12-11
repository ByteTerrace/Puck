namespace Puck.Cli;

/// <summary>What a process the host tracks is, as <c>HostProcesses.RunningStart</c> classifies it from the process's own
/// arguments: the starts whose CPU use the host watches to learn when one has gone idle and gives back its place on the
/// device or the heavy lease (<c>HostIdleness</c>), and the kinds a competing-load report names. A shell, a build and every
/// other process is no start.</summary>
public enum HostStartKind {
    /// <summary>A World booted headless (<c>--headless true</c>).</summary>
    HeadlessWorld,
    /// <summary>A World that opens a window and a GPU device.</summary>
    WindowedWorld,
    /// <summary>A heavy test suite (<c>HostProcesses.IsHeavyTestAssembly</c>) or the machine's heavy lease.</summary>
    HeavySuite,
    /// <summary>A World worker running a test batch, the shape every replica of <c>puck test --reproduce</c> and
    /// <c>--workers</c> takes.</summary>
    ReproduceReplica,
}
