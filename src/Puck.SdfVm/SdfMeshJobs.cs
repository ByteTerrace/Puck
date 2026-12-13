using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>
/// The job pool a mesh bake, a CPU answer of its lattices, or a restore of a published mesh's planes runs on where no host
/// composed one (<see cref="SdfMeshLibrary.Jobs"/>): a tool's bake, a law's. It is the engine's own <see cref="JobPool"/>,
/// sized from the machine (<see cref="JobWorkers.MachineWorkers"/>), made the first time it is asked for and kept for the
/// process's life; its workers are background threads that wait on the pool's semaphore while it is idle, so the process
/// ends whatever they hold. A host that composes a pool hands it to its library, and the process then runs no second one.
/// </summary>
internal static class SdfMeshJobs {
    private static readonly Lazy<JobPool> OfflinePool = new(valueFactory: static () => new JobPool(workers: new JobWorkers(requested: 0)), mode: LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Gets the offline pool, made at the first call.</summary>
    public static JobPool Offline => OfflinePool.Value;

    /// <summary>Returns the pool a library's work runs on: the host's composed pool it names, or the offline pool.</summary>
    /// <param name="library">The library.</param>
    /// <returns>The pool.</returns>
    public static JobPool Of(SdfMeshLibrary library) => (library.Jobs ?? Offline);
}
