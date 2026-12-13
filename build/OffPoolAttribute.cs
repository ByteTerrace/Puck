#nullable enable

namespace Puck;

/// <summary>
/// Why a member's concurrency stands beside the engine's job pool (<c>Puck.Hosting.Jobs.JobPool</c>) rather than on it,
/// which <see cref="OffPoolAttribute"/> names.
/// </summary>
internal enum OffPoolReason {
    /// <summary>The work waits on a file, a socket, a pipe, a device or another process, and completes outside the
    /// pool: a wait on I/O holds no worker, and what it reads enters its owner's work as it completes.</summary>
    Io,
    /// <summary>A thread of its own that runs for its owner's life, beside the pool's workers by design (the audio render
    /// thread, a machine's core, an input or socket loop, a native API's own thread, a warmer that only needs to finish
    /// eventually), or work that waits on such a thread's answer, which no pool worker may wait for.</summary>
    DedicatedThread,
    /// <summary>A verb-driven tool's or a diagnostic's work, which a command asks for and no frame or tick waits on: a
    /// capture's encoder, a diagnostic report, a map a verb draws, a benchmark's report.</summary>
    Tool,
    /// <summary>A reading of the machine (its logical processor count) that describes it or measures a load against it,
    /// and sizes no work.</summary>
    MachineReading,
}

/// <summary>
/// Marks a member whose concurrency stands beside the engine's job pool for a named reason: SCHED001 lets it start a
/// thread or a thread-pool task (<c>Task.Run</c>, <c>Task.Factory.StartNew</c>, <c>Parallel</c>, <c>new Thread</c>,
/// <c>HostThreads.Create</c> or <c>Start</c>, <c>ThreadPool.QueueUserWorkItem</c>) or read
/// <c>Environment.ProcessorCount</c>, anywhere inside it, its lambdas and local functions included; a local function or
/// a lambda carries it too, as a top-level program's must. Every other piece
/// of CPU work in a project held to the rule forks through <c>PoolFork</c> or <c>IForkPool</c> and submits through
/// <c>IBackgroundJobs</c> or <c>JobPool</c>, so the pool's class order and cap protect the frame from it.
/// <para>
/// The type is <c>internal</c> and linked into every project as source (see <c>Directory.Build.props</c>): the analyzer
/// matches it by name.
/// </para>
/// </summary>
/// <param name="reason">Why the member's concurrency stands beside the pool.</param>
[AttributeUsage(validOn: AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property | AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
internal sealed class OffPoolAttribute(OffPoolReason reason) : Attribute {
    /// <summary>Gets why the member's concurrency stands beside the pool.</summary>
    public OffPoolReason Reason { get; } = reason;
}
