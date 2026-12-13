using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>
/// The job pool the renderer's CPU work runs on where no host composed one: a mesh bake or a CPU answer of its lattices
/// whose library names none (<see cref="SdfMeshLibrary.Jobs"/>), a composition's program builds, a mesh region's packs. It
/// is the process's one offline pool (<see cref="JobPool.Offline"/>), so a tool's bake, its presentation, its compiles and
/// its builds share one pool. A host that composes a pool hands it to its library and its residencies, and the process
/// then runs no second one.
/// </summary>
internal static class SdfMeshJobs {
    /// <summary>Gets the offline pool, made at the first call.</summary>
    public static JobPool Offline => JobPool.Offline;
}
