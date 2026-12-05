namespace Puck.SdfVm;

/// <summary>Milestones of the current scene generation as read by presentation consumers.</summary>
public readonly record struct SdfResidencyReadiness(
    long TablesGeneration,
    long KernelGeneration,
    bool StaticGeometryPending,
    bool BakePending,
    bool DeviceRowsPending,
    bool Parked);
