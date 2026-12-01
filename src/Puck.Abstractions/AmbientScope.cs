namespace Puck.Abstractions;

/// <summary>Holds a value in an <see cref="AsyncLocal{T}"/> for the calling flow, and every flow it starts, until the
/// scope is disposed, which restores the value the flow held before: the one shape of an ambient attribution (the ledger
/// a flow counts into, the logs it records into, the meters it counts reads into).</summary>
/// <typeparam name="T">The slot's value.</typeparam>
public readonly struct AmbientScope<T> : IDisposable {
    private readonly AsyncLocal<T>? m_slot;
    private readonly T m_previous;

    private AmbientScope(AsyncLocal<T> slot, T previous) {
        m_slot = slot;
        m_previous = previous;
    }

    /// <summary>Sets <paramref name="slot"/> to <paramref name="value"/> for the calling flow until the returned scope
    /// is disposed.</summary>
    /// <param name="slot">The ambient slot.</param>
    /// <param name="value">The value the flow holds within the scope.</param>
    /// <returns>The scope that restores the slot's previous value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="slot"/> is <see langword="null"/>.</exception>
    public static AmbientScope<T> Enter(AsyncLocal<T> slot, T value) {
        ArgumentNullException.ThrowIfNull(argument: slot);

        var previous = slot.Value!;

        slot.Value = value;
        return new AmbientScope<T>(previous: previous, slot: slot);
    }

    /// <summary>Restores the value the flow held before the scope began; the default scope restores nothing.</summary>
    public void Dispose() {
        if (m_slot is not null) {
            m_slot.Value = m_previous;
        }
    }
}
/// <summary>The values the calling flow, and every flow it starts, is attributed to, innermost first: each push stands
/// over the ones the flow held before it until its scope is disposed, so a flow nested in another attributes its work to
/// both (a compile run inside a compile records into both logs).</summary>
/// <typeparam name="T">What a flow is attributed to.</typeparam>
public sealed class AmbientStack<T> where T : class {
    private readonly AsyncLocal<Frame?> m_top = new();

    /// <summary>Gets the innermost value the calling flow holds, or <see langword="null"/> for none.</summary>
    public Frame? Top => m_top.Value;

    /// <summary>Pushes <paramref name="value"/> over the calling flow's values until the returned scope is
    /// disposed.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The scope that pops it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public AmbientScope<Frame?> Push(T value) {
        ArgumentNullException.ThrowIfNull(argument: value);

        return AmbientScope<Frame?>.Enter(slot: m_top, value: new Frame(parent: m_top.Value, value: value));
    }
    /// <summary>Holds no value for the calling flow until the returned scope is disposed, which restores the values it
    /// held.</summary>
    /// <returns>The scope that restores them.</returns>
    public AmbientScope<Frame?> Clear() => AmbientScope<Frame?>.Enter(slot: m_top, value: null);

    /// <summary>One value of the stack, and the values it stands over.</summary>
    public sealed class Frame {
        internal Frame(T value, Frame? parent) {
            Value = value;
            Parent = parent;
        }

        /// <summary>Gets the value.</summary>
        public T Value { get; }
        /// <summary>Gets the frame this one stands over, or <see langword="null"/> for the outermost.</summary>
        public Frame? Parent { get; }
    }
}
