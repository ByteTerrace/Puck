namespace Puck.SdfVm;

/// <summary>The outcome of a residency product at the milestone a consumer needs.</summary>
public enum SdfProductOutcome : byte {
    Pending,
    Ready,
    Empty,
    Refused,
    Failed,
}

public enum SdfProductMilestone : byte {
    Requested,
    CpuResult,
    DevicePlacement,
    Uploaded,
    RowsPublished,
}

/// <summary>Progress of the meshes named by the current tables.</summary>
public readonly record struct SdfProductReadiness(SdfProductMilestone Milestone, SdfProductOutcome Outcome) {
    public bool Ready => Outcome is SdfProductOutcome.Ready or SdfProductOutcome.Empty;
}

/// <summary>Milestones of the current scene generation as read by presentation consumers.</summary>
public readonly record struct SdfResidencyReadiness(
    long TablesGeneration,
    long KernelGeneration,
    bool StaticGeometryPending,
    bool BakePending,
    bool DeviceRowsPending,
    bool Parked) {
    public SdfProductOutcome GeometryOutcome { get; init; }
    public SdfProductReadiness Device { get; init; }
}
