namespace Puck.SdfVm;

/// <summary>The outcome of a residency product at the milestone a consumer needs.</summary>
public enum SdfProductOutcome : byte {
    Pending,
    Ready,
    Empty,
    ShapeRefused,
    Refused,
    Failed,
}

/// <summary>The volume layout generation and lighting era whose milestones are being read.</summary>
public readonly record struct SdfLightingTicket(long Layout, long Era);

/// <summary>A volume's live readiness. Lit serves the edit clock. Pending names what holds a reading, and Behind marks
/// a standing shortfall under motion. The deadline uses the volume's TimeProvider clock.</summary>
public readonly record struct SdfLightingReadiness(SdfLightingTicket Ticket, bool Lit, bool Behind, string? Pending,
    long? OldestReadableDebtDeadline, long CameraRevision) {
    public bool Settled => Pending is null;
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
    public bool Ready => Milestone == SdfProductMilestone.RowsPublished && Outcome is SdfProductOutcome.Ready or SdfProductOutcome.Empty;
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
    public SdfLightingReadiness Lighting { get; init; }
}
