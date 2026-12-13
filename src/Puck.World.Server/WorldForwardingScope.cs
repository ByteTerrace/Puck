namespace Puck.World.Server;

/// <summary>Bounds local forwarding traversal without retaining request or simulation state: the hops a traversal has
/// taken on the calling thread, carried across a hop that crosses a destination's mailbox
/// (<see cref="Resume"/>), so a broken route that forms a cycle refuses after the bound whether its hops nest on one
/// stack or run one tick boundary at a time.</summary>
internal readonly struct WorldForwardingScope : IDisposable {
    // Traversal bound, not an authored gameplay rule. Remote request workers own their own traversal scope.
    private const int MaximumDepth = 64;

    [ThreadStatic] private static int Depth;

    private readonly int m_previous;

    private WorldForwardingScope(int previous) => m_previous = previous;

    /// <summary>Gets the hops the calling thread's traversal has taken, which a hop that crosses a mailbox carries to the
    /// work it posts.</summary>
    public static int Taken => Depth;

    /// <summary>Restores the calling thread's reading from before the scope.</summary>
    public void Dispose() => Depth = m_previous;
    /// <summary>Takes one more hop on the calling thread's traversal.</summary>
    /// <param name="scope">The scope that gives the hop back, when this returns <see langword="true"/>.</param>
    /// <param name="reason">The refusal when the traversal has taken the most hops it may.</param>
    /// <returns><see langword="false"/> past the bound.</returns>
    public static bool TryEnter(out WorldForwardingScope scope, out string reason) {
        scope = default;
        if (Depth >= MaximumDepth) {
            reason = $"local forwarding exceeds {MaximumDepth} hops; the route may contain a cycle";
            return false;
        }
        scope = new WorldForwardingScope(previous: Depth);
        Depth++;
        reason = string.Empty;
        return true;
    }
    /// <summary>Resumes, on the thread that runs a hop's posted work, the traversal that posted it, at the hops it had
    /// taken (<see cref="Taken"/>), until the scope is disposed.</summary>
    /// <param name="taken">The hops the posting traversal had taken.</param>
    /// <returns>The scope that restores the calling thread's own reading.</returns>
    public static WorldForwardingScope Resume(int taken) {
        var scope = new WorldForwardingScope(previous: Depth);

        Depth = taken;
        return scope;
    }
}
