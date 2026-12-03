namespace Puck.State;

/// <summary>An <see cref="IArenaRowFold"/> that answers a value from what it was handed.</summary>
/// <typeparam name="TResult">The answer's type.</typeparam>
public interface IArenaRowAnswer<out TResult> : IArenaRowFold {
    /// <summary>Returns the answer over the numbers the fold holds now.</summary>
    /// <returns>The answer.</returns>
    TResult Answer();
}
/// <summary>
/// One aggregate over a row's live numbers, kept current by an <see cref="ArenaRowMirror"/> and read by any number of
/// threads: the answer for the row as it last stood is published whole, so a read whose row has not moved since takes
/// it without locking, and one whose row moved syncs the mirror, which hands the fold only what changed. A read that
/// meets another thread's sync answers from a fold of its own, rebuilt from the row, so it never waits and never
/// disturbs the shared one.
/// </summary>
/// <typeparam name="TFold">The fold.</typeparam>
/// <typeparam name="TResult">The answer's type.</typeparam>
/// <remarks>Every answer equals the fold rebuilt from the row's live numbers at the read, which is what
/// <see cref="ArenaRowMirror"/>'s invariant guarantees of the shared fold and a fresh fold's rebuild gives directly.</remarks>
public sealed class ArenaRowAggregate<TFold, TResult> where TFold : class, IArenaRowAnswer<TResult> {
    // One published answer: immutable, so concurrent readers see it whole or not at all.
    private sealed record Published(StateArena Arena, ulong Generation, ulong Tick, ulong EngineTick, bool Timed, TResult Answer) {
        public bool Holds(StateArena arena, ulong generation, in ArenaTime time) =>
            (ReferenceEquals(objA: Arena, objB: arena) && (Generation == generation) && (!Timed || ((Tick == time.Tick) && (EngineTick == time.EngineTick))));
    }

    private readonly Lock m_gate = new();
    private readonly Func<TFold> m_create;
    private readonly TFold m_fold;
    private Published? m_published;

    /// <summary>Initializes a new instance of the <see cref="ArenaRowAggregate{TFold, TResult}"/> class over one row.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="create">Creates an empty fold: the shared one now, and a private one for a read that meets another
    /// thread's sync.</param>
    /// <exception cref="ArgumentNullException"><paramref name="create"/> is <see langword="null"/>.</exception>
    public ArenaRowAggregate(int rowOrdinal, Func<TFold> create) {
        ArgumentNullException.ThrowIfNull(argument: create);
        m_create = create;
        m_fold = create();
        Mirror = new ArenaRowMirror(rowOrdinal: rowOrdinal);
    }

    /// <summary>Gets the mirror that keeps the shared fold current, whose counts say how its work was spent.</summary>
    public ArenaRowMirror Mirror { get; }

    /// <summary>Returns the aggregate's answer over the row's live numbers.</summary>
    /// <param name="arena">The arena.</param>
    /// <param name="time">The clocks live numbers are read at.</param>
    /// <param name="scratch">The calling thread's scratch, which lends a read that meets another thread's sync its
    /// buffer.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="arena"/> or <paramref name="scratch"/> is <see langword="null"/>.</exception>
    public TResult Read(StateArena arena, in ArenaTime time, Puck.Abstractions.Memory.ScratchContext scratch) {
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: scratch);
        var row = Mirror.RowOrdinal;
        var generation = arena.RowGeneration(rowOrdinal: row);

        if ((Volatile.Read(location: ref m_published) is { } published) && published.Holds(arena: arena, generation: generation, time: in time)) {
            return published.Answer;
        }
        if (!m_gate.TryEnter()) {
            var own = m_create();

            ArenaRowMirror.Fill(arena: arena, fold: own, rowOrdinal: row, scratch: scratch, time: in time);
            return own.Answer();
        }
        try {
            _ = Mirror.Sync(arena: arena, fold: m_fold, time: in time);
            var answer = m_fold.Answer();

            Volatile.Write(location: ref m_published, value: new Published(Answer: answer, Arena: arena, EngineTick: time.EngineTick, Generation: generation,
                Tick: time.Tick, Timed: arena.Layout[row].HasTraits));
            return answer;
        } finally {
            m_gate.Exit();
        }
    }
}
