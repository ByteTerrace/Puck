namespace Puck.SdfVm;

/// <summary>What keeps an irradiance volume settling (<see cref="SdfMeshIrradiance.Settling"/>): each term that holds,
/// so a reader that times a wait names the work it waited on. Presentation only.</summary>
[Flags]
public enum SdfMeshSettling {
    /// <summary>Nothing: the volume has settled.</summary>
    None = 0,
    /// <summary>A camera sample is in flight or faulted.</summary>
    CameraSample = (1 << 0),
    /// <summary>The worker is tracing or relighting probes, or faulted.</summary>
    Worker = (1 << 1),
    /// <summary>A trace scene is building, awaiting a retry after refusal, or faulted.</summary>
    Build = (1 << 2),
    /// <summary>The volume waits out a fault before it rebuilds.</summary>
    Recovering = (1 << 3),
    /// <summary>The scene stands and the volume owes probes a trace or a relight the worker has not started.</summary>
    Owed = (1 << 4),
    /// <summary>A window's refill is owed.</summary>
    Refill = (1 << 5),
    /// <summary>The volume table's replacement for a new layout is owed.</summary>
    VolumeAllocation = (1 << 6),
    /// <summary>Probes landed that the volume table does not publish yet.</summary>
    Unpublished = (1 << 7),
    /// <summary>The latest frame wrote probes into the volume table.</summary>
    Wrote = (1 << 8),
    /// <summary>The lighting changed and waits for its capture, which a frame that does not converge its lighting takes at
    /// most once a capture interval.</summary>
    Capture = (1 << 9),
    /// <summary>The sky lights the volume and the map of its latest projection is still owed from the device
    /// (<see cref="SdfWorldTables.SkyReading"/>), so the sky the probes are relit under may not yet be the sky shown.</summary>
    SkyReading = (1 << 10),
}
