namespace Puck.Maths;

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
    public TAggregate Aggregate => TMonoid.Combine(left: ((m_front == 0) ? TMonoid.Empty : m_items[(m_front - 1)]), right: m_backAggregate);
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
        if (Count == m_items.Length) {
            TryPop();
        }

        Append(value: value);
    }
    /// <summary>Forgets the oldest value.</summary>
    /// <returns><see langword="false"/> when the window holds none.</returns>
    public bool TryPop() {
        if (m_front == 0) {
            if (m_back == 0) {
                return false;
            }

            Turn();
        }

        m_front--;

        return true;
    }
    /// <summary>Adds a value unless the window is full: the first-in first-out queue's enqueue.</summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="false"/> when the window holds <see cref="Capacity"/> values, which it leaves as they were.</returns>
    public bool TryPush(TValue value) {
        if (Count == m_items.Length) {
            return false;
        }

        Append(value: value);

        return true;
    }

    private void Append(TValue value) {
        var unit = TMonoid.Unit(value: value);

        m_items[(m_items.Length - m_back - 1)] = unit;
        m_back++;
        m_backAggregate = TMonoid.Combine(left: m_backAggregate, right: unit);
    }
    // The back's n summaries sit at [Length - n, Length), newest lowest. Writing the front's k-th slot (the summary of the
    // k-th newest value and every older one) at index k, below the slot it reads at Length - n + k, overwrites nothing a
    // later step still reads.
    private void Turn() {
        var count = m_back;
        var start = (m_items.Length - count);
        var running = m_items[start];

        m_items[0] = running;

        for (var index = 1; (index < count); index++) {
            running = TMonoid.Combine(left: m_items[(start + index)], right: running);
            m_items[index] = running;
        }

        m_back = 0;
        m_backAggregate = TMonoid.Empty;
        m_front = count;
    }
}
