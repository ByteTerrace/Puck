using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// What a background build of a frame source runs as its last step with the program it finished
/// (<see cref="ISdfFrameSource.ObserveBuilds"/>): made on the source's capturing thread as the build starts, from what the
/// observer reads there under its own locks, and run at most once on the build's thread (a unit of its job on the pool, or
/// an offline capture's own), which takes none of them. A residency's is its mesh bake's plan ahead
/// (<see cref="SdfMeshPathBake.PlanAhead"/>). The build disposes it once, run or not: a build that faults, is dropped or
/// shares the held program's field lets it go unrun.
/// </summary>
public interface ISdfBuildObservation : IDisposable {
    /// <summary>Takes the program the build finished, before any frame carries it.</summary>
    /// <param name="program">The program the build finished.</param>
    /// <param name="transforms">The dynamic transforms the program was emitted under, the source's to write again once
    /// this returns.</param>
    /// <param name="delta">The delta from the program built before it (<see cref="SdfFrame.ProgramDelta"/>), or
    /// <see langword="null"/> for none.</param>
    void Built(SdfProgram program, IReadOnlyList<DynamicTransform> transforms, SdfProgramDelta? delta);
}
