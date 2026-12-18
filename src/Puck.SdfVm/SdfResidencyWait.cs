namespace Puck.SdfVm;

/// <summary>What a residency's views wait on (<see cref="SdfWorldResidency.Wait"/>), coarsely.</summary>
public enum SdfResidencyWaitKind {
    /// <summary>The frame's content: its source's capture or program, or the tables built from them.</summary>
    Content,
    /// <summary>The pipelines a driver translates its kernels into, which takes seconds each with its cache cold.</summary>
    Shaders,
    /// <summary>The meshes of the groups a view sees, which a first start bakes and a later start reads back.</summary>
    Shapes,
    /// <summary>The bake or device could not supply some of the requested geometry.</summary>
    ShapesUnavailable,
    /// <summary>The residency's waking from parked.</summary>
    Waking,
    /// <summary>The convergence of its lighting.</summary>
    Lighting,
}

/// <summary>What a residency's views wait on, and how far it has come where that can be known.</summary>
/// <param name="Kind">What they wait on.</param>
/// <param name="Built">For <see cref="SdfResidencyWaitKind.Shaders"/>, how many of <paramref name="Total"/> pipelines
/// are built.</param>
/// <param name="Total">For <see cref="SdfResidencyWaitKind.Shaders"/>, how many pipelines the residency leases.</param>
/// <param name="Owed">For <see cref="SdfResidencyWaitKind.Shapes"/>, how many mesh groups still owe the frame
/// (<see cref="SdfMeshPathBake.OwedGroups"/>).</param>
public readonly record struct SdfResidencyWait(SdfResidencyWaitKind Kind, int Built = 0, int Total = 0, int Owed = 0) {
    /// <summary>Describes a shape wait, including an unavailable product at either milestone.</summary>
    /// <param name="owed">Groups still owed by the bake.</param>
    /// <param name="geometry">The bake's outcome.</param>
    /// <param name="placement">The device table's outcome.</param>
    /// <returns>The wait to report to the player.</returns>
    public static SdfResidencyWait ForShapes(int owed, SdfProductOutcome geometry, SdfProductOutcome placement) {
        static bool Unavailable(SdfProductOutcome outcome) => outcome is SdfProductOutcome.Refused or SdfProductOutcome.ShapeRefused or SdfProductOutcome.Failed;

        return (Unavailable(outcome: geometry) || Unavailable(outcome: placement))
            ? new(Kind: SdfResidencyWaitKind.ShapesUnavailable)
            : new(Kind: SdfResidencyWaitKind.Shapes, Owed: owed);
    }
}
