using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

/// <summary>
/// A residency's capture of one bake dispatch (<see cref="SdfMeshBakeCapture"/>). The console arms it, the bake
/// claims a matching batch or geometry packet, and a worker writes the file or waits for a mismatch.
/// </summary>
public sealed class SdfMeshBakeCaptureArm {
    // One immutable request keeps stage and selector together across the console and GPU threads. An older
    // completion can only rearm its own request, even if the console chose the same path twice.
    internal sealed record Request(string Path, string Note, bool UntilMiss, int? Selector, SdfGeometryKind? Geometry, int Skipped = 0, bool Taken = false);
    private Request? m_request;
    private string? m_latest;

    internal Request? Pending => Volatile.Read(ref m_request) is { Taken: false } request ? request : null;

    /// <summary>Gets the latest capture's outcome, or null before any finished.</summary>
    public string? Latest => Volatile.Read(ref m_latest);
    /// <summary>Gets whether a capture is armed and not yet taken.</summary>
    public bool Armed => Pending is not null;
    /// <summary>Gets whether the request waits for a mismatch against the CPU.</summary>
    public bool UntilMiss => Volatile.Read(ref m_request)?.UntilMiss == true;
    /// <summary>Gets how many matching dispatches the request has passed over.</summary>
    public int Skipped => Volatile.Read(ref m_request)?.Skipped ?? 0;
    /// <summary>Gets the requested group selector, or null for any.</summary>
    public int? Selector => Volatile.Read(ref m_request)?.Selector;
    /// <summary>Gets the requested geometry operation, or null for the gradient and surface kernels.</summary>
    public SdfGeometryKind? Geometry => Volatile.Read(ref m_request)?.Geometry;

    /// <summary>Arms a capture, replacing the previous request.</summary>
    /// <param name="path">The file the capture is written to.</param>
    /// <param name="note">A note describing the source of the capture.</param>
    /// <param name="untilMiss">Wait for a distance or error sample miss in a field batch, or a geometry
    /// answer that misses the CPU oracle.</param>
    /// <param name="selector">The group selector, or null for any group.</param>
    /// <param name="geometry">A geometry operation, or null for the gradient and surface kernels.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    public void Arm(string path, string note, bool untilMiss = false, int? selector = null, SdfGeometryKind? geometry = null) {
        ArgumentException.ThrowIfNullOrEmpty(path);
        Volatile.Write(ref m_request, new Request(path, note, untilMiss, selector, geometry));
    }

    internal Request? Take(Request pending) {
        var taken = pending with { Taken = true };
        return ReferenceEquals(Interlocked.CompareExchange(ref m_request, taken, pending), pending) ? taken : null;
    }

    internal void Rearm(Request taken) {
        var next = taken with { Skipped = taken.Skipped + 1, Taken = false };
        _ = Interlocked.CompareExchange(ref m_request, next, taken);
    }

    internal void Finish(string outcome) => Volatile.Write(ref m_latest, outcome);
}
