namespace Puck.SdfVm;

/// <summary>
/// A residency's armed capture of its next mesh bake batch that asks for gradients (<see cref="SdfMeshBakeCapture"/>):
/// the console arms it with a path, the bake's GPU work takes it when it records such a batch, and writes the file once
/// the batch's samples are back.
/// <para>Thread-safe: armed from any thread, taken on the thread that records background work, finished on a reader.</para>
/// </summary>
public sealed class SdfMeshBakeCaptureArm {
    private string? m_path;
    private string? m_note;
    private string? m_latest;
    private volatile bool m_untilMiss;
    private int m_skipped;
    // The selector, widened, or AnySelector for any batch.
    private const long AnySelector = long.MinValue;
    private long m_selector = AnySelector;

    /// <summary>Gets the latest capture's outcome (its path and what it holds, or why it failed), or
    /// <see langword="null"/> before any finished.</summary>
    public string? Latest => Volatile.Read(location: ref m_latest);
    /// <summary>Gets whether a capture is armed and not yet taken.</summary>
    public bool Armed => (Volatile.Read(location: ref m_path) is not null);

    /// <summary>Gets whether the armed capture waits for a batch whose device samples miss the CPU's.</summary>
    public bool UntilMiss => m_untilMiss;
    /// <summary>Gets how many batches the armed capture has passed over since it was armed.</summary>
    public int Skipped => Volatile.Read(location: ref m_skipped);
    /// <summary>Gets the group selector a captured batch must hold a lattice of, or <see langword="null"/> for any.</summary>
    public int? Selector => ((Volatile.Read(location: ref m_selector) is var selector and not AnySelector) ? ((int)selector) : null);

    /// <summary>Arms a capture of the next batch that asks for gradients, replacing any armed one not yet taken.</summary>
    /// <param name="path">The file the capture is written to.</param>
    /// <param name="note">A note written into the capture (<see cref="SdfMeshBakeCapture.Note"/>): where it came from.</param>
    /// <param name="untilMiss">Whether to pass over every batch whose device samples match the CPU's in distance and
    /// hold no error sample (<see cref="SdfMeshBakeReplay.Compare"/>), taking the first that misses.</param>
    /// <param name="selector">The group selector a captured batch must hold a lattice of, or <see langword="null"/> for
    /// any batch.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    public void Arm(string path, string note, bool untilMiss = false, int? selector = null) {
        ArgumentException.ThrowIfNullOrEmpty(argument: path);
        m_untilMiss = untilMiss;
        Volatile.Write(location: ref m_selector, value: (selector ?? AnySelector));
        Volatile.Write(location: ref m_skipped, value: 0);
        Volatile.Write(location: ref m_note, value: note);
        Volatile.Write(location: ref m_path, value: path);
    }

    // Takes the armed capture once, for the batch being recorded.
    internal (string Path, string Note)? Take() =>
        ((Interlocked.Exchange(location1: ref m_path, value: null) is { } path) ? (path, (Volatile.Read(location: ref m_note) ?? string.Empty)) : null);
    // Arms the same capture again for the next batch, counting the batch passed over.
    internal void Rearm(string path, string note) {
        _ = Interlocked.Increment(location: ref m_skipped);
        Volatile.Write(location: ref m_note, value: note);
        Volatile.Write(location: ref m_path, value: path);
    }
    // Records a finished capture's outcome.
    internal void Finish(string outcome) => Volatile.Write(location: ref m_latest, value: outcome);
}
