namespace Puck.Maths;

/// <summary>Indexed slot storage for the two-stack sliding window algorithm in <see cref="SlidingAggregate"/>. A
/// struct implementer lets callers back the window by an array or by arena columns without copying the window or
/// duplicating the algorithm.</summary>
/// <typeparam name="TAggregate">The summary stored in each slot.</typeparam>
public interface ISlidingAggregateStore<TAggregate> {
    /// <summary>Gets the slot count (the window's capacity, at least one).</summary>
    int Capacity { get; }

    /// <summary>Reads the summary at <paramref name="index"/> (<c>0 &lt;= index &lt; Capacity</c>).</summary>
    /// <param name="index">The slot index.</param>
    /// <returns>The stored summary.</returns>
    TAggregate Read(int index);
    /// <summary>Writes <paramref name="value"/> to <paramref name="index"/> (<c>0 &lt;= index &lt; Capacity</c>).</summary>
    /// <param name="index">The slot index.</param>
    /// <param name="value">The summary to store.</param>
    void Write(int index, TAggregate value);
}

/// <summary>
/// The two-stack sliding-window aggregation operations over any <see cref="ISlidingAggregateStore{TAggregate}"/>:
/// shared by <see cref="SlidingAggregate{TMonoid, TValue, TAggregate}"/> (array-backed) and state-arena window rows.
/// </summary>
public static class SlidingAggregate {
    /// <summary>Returns the summary of all values currently held, oldest first, in constant time.</summary>
    public static TAggregate Aggregate<TMonoid, TValue, TAggregate, TStore>(ref TStore store, int front, TAggregate backAggregate)
        where TMonoid : struct, IAggregateMonoid<TValue, TAggregate>
        where TStore : struct, ISlidingAggregateStore<TAggregate> =>
        TMonoid.Combine(
            left: ((front == 0) ? TMonoid.Empty : store.Read(index: (front - 1))),
            right: backAggregate
        );

    /// <summary>Adds <paramref name="value"/>, evicting the oldest entry first when the window is full.</summary>
    public static void Push<TMonoid, TValue, TAggregate, TStore>(
        ref TStore store,
        ref int front,
        ref int back,
        ref TAggregate backAggregate,
        TValue value
    )
        where TMonoid : struct, IAggregateMonoid<TValue, TAggregate>
        where TStore : struct, ISlidingAggregateStore<TAggregate> {
        if ((front + back) == store.Capacity) {
            _ = TryPop<TMonoid, TValue, TAggregate, TStore>(
                back: ref back,
                backAggregate: ref backAggregate,
                front: ref front,
                store: ref store
            );
        }

        Append<TMonoid, TValue, TAggregate, TStore>(
            back: ref back,
            backAggregate: ref backAggregate,
            store: ref store,
            value: value
        );
    }

    /// <summary>Adds <paramref name="value"/> unless the window is already full.</summary>
    /// <returns><see langword="true"/> when accepted; <see langword="false"/> when full.</returns>
    public static bool TryPush<TMonoid, TValue, TAggregate, TStore>(
        ref TStore store,
        ref int front,
        ref int back,
        ref TAggregate backAggregate,
        TValue value
    )
        where TMonoid : struct, IAggregateMonoid<TValue, TAggregate>
        where TStore : struct, ISlidingAggregateStore<TAggregate> {
        if ((front + back) == store.Capacity) {
            return false;
        }

        Append<TMonoid, TValue, TAggregate, TStore>(
            back: ref back,
            backAggregate: ref backAggregate,
            store: ref store,
            value: value
        );

        return true;
    }

    /// <summary>Evicts the oldest value, turning the back stack into the front stack when the front is empty.</summary>
    /// <returns><see langword="false"/> when empty.</returns>
    public static bool TryPop<TMonoid, TValue, TAggregate, TStore>(
        ref TStore store,
        ref int front,
        ref int back,
        ref TAggregate backAggregate
    )
        where TMonoid : struct, IAggregateMonoid<TValue, TAggregate>
        where TStore : struct, ISlidingAggregateStore<TAggregate> {
        if (front == 0) {
            if (back == 0) {
                return false;
            }

            Turn<TMonoid, TValue, TAggregate, TStore>(
                back: ref back,
                backAggregate: ref backAggregate,
                front: ref front,
                store: ref store
            );
        }

        front--;

        return true;
    }

    /// <summary>Computes the pure (non-mutating) summary of all entries in a timestamped two-stack window whose tick
    /// is at least <paramref name="minTickInclusive"/> (timestamps assumed monotonically non-decreasing in push order).</summary>
    public static TimestampedAggregate<TAggregate> AggregateSince<TMonoid, TValue, TAggregate, TStore>(
        ref TStore store,
        int front,
        int back,
        TimestampedAggregate<TAggregate> backAggregate,
        long minTickInclusive,
        out int liveCount
    )
        where TMonoid : struct, IAggregateMonoid<TValue, TAggregate>
        where TStore : struct, ISlidingAggregateStore<TimestampedAggregate<TAggregate>> {
        if ((front + back) == 0) {
            liveCount = 0;
            return TimestampedMonoid<TMonoid, TValue, TAggregate>.Empty;
        }

        // Fast path 1: every entry is live.
        if (front > 0) {
            var oldest = store.Read(index: (front - 1));

            if (oldest.OldestTick >= minTickInclusive) {
                liveCount = (front + back);
                return TimestampedMonoid<TMonoid, TValue, TAggregate>.Combine(left: oldest, right: backAggregate);
            }

            // Front has some expired entries. Check whether the newest front entry (index 0) is live.
            var newestFront = store.Read(index: 0);

            if (newestFront.OldestTick >= minTickInclusive) {
                // Binary search front[0..front-1]: OldestTick decreases as index increases (index 0 is newest, front-1 is oldest).
                // Find the largest index `low` with store.Read(low).OldestTick >= minTickInclusive.
                var low = 0;
                var high = (front - 1);

                while (low < high) {
                    var mid = (low + ((high - low + 1) >> 1));

                    if (store.Read(index: mid).OldestTick >= minTickInclusive) {
                        low = mid;
                    } else {
                        high = (mid - 1);
                    }
                }

                liveCount = ((low + 1) + back);
                return TimestampedMonoid<TMonoid, TValue, TAggregate>.Combine(
                    left: store.Read(index: low),
                    right: backAggregate
                );
            }
        }

        // Front is empty or completely expired; inspect back stack alone.
        if (back == 0) {
            liveCount = 0;
            return TimestampedMonoid<TMonoid, TValue, TAggregate>.Empty;
        }
        if (backAggregate.OldestTick >= minTickInclusive) {
            liveCount = back;
            return backAggregate;
        }

        // Back has some expired entries: newest sits at (Capacity - back), oldest at (Capacity - 1).
        var start = (store.Capacity - back);
        var newestBack = store.Read(index: start);

        if (newestBack.OldestTick < minTickInclusive) {
            liveCount = 0;
            return TimestampedMonoid<TMonoid, TValue, TAggregate>.Empty;
        }

        var running = newestBack;
        var count = 1;

        for (var index = 1; (index < back); index++) {
            var item = store.Read(index: (start + index));

            if (item.OldestTick < minTickInclusive) {
                break;
            }

            running = TimestampedMonoid<TMonoid, TValue, TAggregate>.Combine(left: item, right: running);
            count++;
        }

        liveCount = count;
        return running;
    }

    private static void Append<TMonoid, TValue, TAggregate, TStore>(
        ref TStore store,
        ref int back,
        ref TAggregate backAggregate,
        TValue value
    )
        where TMonoid : struct, IAggregateMonoid<TValue, TAggregate>
        where TStore : struct, ISlidingAggregateStore<TAggregate> {
        var unit = TMonoid.Unit(value: value);

        store.Write(index: (store.Capacity - back - 1), value: unit);
        back++;
        backAggregate = TMonoid.Combine(left: backAggregate, right: unit);
    }

    // The back's n summaries sit at [Capacity - n, Capacity), newest lowest. Writing the front's k-th slot (the
    // summary of the k-th newest value and every older one) at index k, below the slot it reads at Capacity - n + k,
    // overwrites nothing a later step still reads.
    private static void Turn<TMonoid, TValue, TAggregate, TStore>(
        ref TStore store,
        ref int front,
        ref int back,
        ref TAggregate backAggregate
    )
        where TMonoid : struct, IAggregateMonoid<TValue, TAggregate>
        where TStore : struct, ISlidingAggregateStore<TAggregate> {
        var count = back;
        var start = (store.Capacity - count);
        var running = store.Read(index: start);

        store.Write(index: 0, value: running);

        for (var index = 1; (index < count); index++) {
            running = TMonoid.Combine(left: store.Read(index: (start + index)), right: running);
            store.Write(index: index, value: running);
        }

        back = 0;
        backAggregate = TMonoid.Empty;
        front = count;
    }
}

/// <summary>
/// The summary of the most recent values pushed, over a window or a first-in first-out queue, in amortised constant time
/// per push and pop, constant time per read and memory fixed at construction. The summary is any
/// <see cref="IAggregateMonoid{TValue, TAggregate}"/>: a minimum, a sum, a pair of extremes, a composition. A window never
/// subtracts what leaves it, so an operation with no inverse (a minimum) costs what an invertible one does, and a sum is
/// the sum of exactly the values the window holds.
/// </summary>
/// <remarks>
/// <para>Two stacks share one array. The back stack holds each new value's summary at the array's high end, growing down,
/// with one running summary of all of them. The front stack holds, at the low end growing up, the summary of everything
/// from each element to the newest of the front, so its top is the summary of the whole front and the oldest element is
/// the top. A pop that finds the front empty turns the back into the front in place, a single pass from the newest
/// value, which reads each slot before it writes it; every value takes part in one such pass. A read combines the front's
/// top with the back's running summary, oldest first. The two stacks never hold more than <see cref="Capacity"/> values
/// together, so they never meet.</para>
/// <para>The two-stack technique of https://orlp.net/blog/two-stack-sliding-window-aggregation/. Not thread-safe.</para>
/// </remarks>
/// <typeparam name="TMonoid">The summary: a struct the type parameter binds statically, so a push calls no delegate or
/// virtual member.</typeparam>
/// <typeparam name="TValue">One value pushed.</typeparam>
/// <typeparam name="TAggregate">The summary of the values held.</typeparam>
public sealed class SlidingAggregate<TMonoid, TValue, TAggregate>
    where TMonoid : struct, IAggregateMonoid<TValue, TAggregate> {
    private readonly struct ArrayStore(TAggregate[] items) : ISlidingAggregateStore<TAggregate> {
        public int Capacity => items.Length;
        public TAggregate Read(int index) => items[index];
        public void Write(int index, TAggregate value) => items[index] = value;
    }

    private readonly TAggregate[] m_items;
    private TAggregate m_backAggregate = TMonoid.Empty;
    private int m_back;
    private int m_front;

    /// <summary>Initializes an empty window.</summary>
    /// <param name="capacity">The most values held at once; at least one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is below one.</exception>
    public SlidingAggregate(int capacity) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: capacity, other: 1);
        m_items = new TAggregate[capacity];
    }

    /// <summary>Gets the summary of the values held, oldest first; <see cref="IAggregateMonoid{TValue, TAggregate}.Empty"/>
    /// while it holds none.</summary>
    public TAggregate Aggregate {
        get {
            var store = new ArrayStore(items: m_items);
            return SlidingAggregate.Aggregate<TMonoid, TValue, TAggregate, ArrayStore>(
                backAggregate: m_backAggregate,
                front: m_front,
                store: ref store
            );
        }
    }
    /// <summary>Gets the most values the window holds at once.</summary>
    public int Capacity => m_items.Length;
    /// <summary>Gets the values the window holds, at most its capacity.</summary>
    public int Count => (m_front + m_back);

    /// <summary>Forgets every value.</summary>
    public void Clear() {
        if (System.Runtime.CompilerServices.RuntimeHelpers.IsReferenceOrContainsReferences<TAggregate>()) {
            Array.Clear(array: m_items);
        }

        m_back = 0;
        m_backAggregate = TMonoid.Empty;
        m_front = 0;
    }
    /// <summary>Adds a value, forgetting the oldest first when the window is full: the fixed-capacity window.</summary>
    /// <param name="value">The value.</param>
    public void Push(TValue value) {
        var store = new ArrayStore(items: m_items);
        SlidingAggregate.Push<TMonoid, TValue, TAggregate, ArrayStore>(
            back: ref m_back,
            backAggregate: ref m_backAggregate,
            front: ref m_front,
            store: ref store,
            value: value
        );
    }
    /// <summary>Forgets the oldest value.</summary>
    /// <returns><see langword="false"/> when the window holds none.</returns>
    public bool TryPop() {
        var store = new ArrayStore(items: m_items);
        return SlidingAggregate.TryPop<TMonoid, TValue, TAggregate, ArrayStore>(
            back: ref m_back,
            backAggregate: ref m_backAggregate,
            front: ref m_front,
            store: ref store
        );
    }
    /// <summary>Adds a value unless the window is full: the first-in first-out queue's enqueue.</summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="false"/> when the window holds <see cref="Capacity"/> values, which it leaves as they were.</returns>
    public bool TryPush(TValue value) {
        var store = new ArrayStore(items: m_items);
        return SlidingAggregate.TryPush<TMonoid, TValue, TAggregate, ArrayStore>(
            back: ref m_back,
            backAggregate: ref m_backAggregate,
            front: ref m_front,
            store: ref store,
            value: value
        );
    }
}
