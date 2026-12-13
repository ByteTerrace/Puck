using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>
/// The job pool a mesh bake, or a CPU answer of its lattices, runs on where no host composed one
/// (<see cref="SdfMeshLibrary.Jobs"/>): a tool's bake, a law's. It is the process's offline pool
/// (<see cref="JobPool.Offline"/>), sized from the machine (<see cref="JobWorkers.MachineWorkers"/>), made the first time
/// any of the process's work asks for it and kept for the process's life, so a tool's bake, its compiles and its builds
/// share one pool. A host that composes a pool hands it to its library, and the process then runs no second one.
/// </summary>
internal static class SdfMeshJobs {
    /// <summary>Gets the offline pool, made at the first call.</summary>
    public static JobPool Offline => JobPool.Offline;
}
