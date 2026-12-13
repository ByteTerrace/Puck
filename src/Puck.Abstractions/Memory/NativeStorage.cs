namespace Puck.Abstractions.Memory;

/// <summary>
/// The native storage of one owner whose end no caller names: a state arena, its journal and its scratch, a delivery's
/// pooled copies. Each block the owner holds (an <see cref="OwnedBuffer{T}"/>, or any disposable that frees native
/// storage) is registered here, and all of them are freed together, when the owner disposes this, or, for an owner that
/// is dropped without disposing, when the collector finds this unreachable. The finalizer is that recovery and nothing
/// more: the owner's own disposal is the prompt release, and a block it stops using it frees at once
/// (<see cref="Free"/>).
/// </summary>
/// <remarks>
/// <para>Invariant: a block registered here is freed exactly once, by the first of <see cref="Free"/>, <see cref="Dispose"/>
/// or the finalizer to reach it, and only once nothing can reach this storage, its owner or the block through either.
/// The owner holds this storage for as long as it holds any of its blocks, so the finalizer runs only once the owner and
/// every block it named are unreachable too; a block handed to another storage (<see cref="Move"/>) leaves this one's
/// care. Where it stops: a span or pointer taken from a block roots nothing, so the finalizer cannot see a read through
/// one. An owner whose holder may drop it while one of its own calls still reads a span is disposed by that holder
/// instead (a temporary in a <see langword="using"/>), which keeps it reachable until the read has ended.</para>
/// <para>Thread-safe: registration, release and transfer take one short lock, so storage a pooled owner returns from
/// another thread may be registered and freed there. Reading and writing a block is the block's own business.</para>
/// </remarks>
public sealed class NativeStorage : IDisposable {
    private readonly Lock m_gate = new();
    private readonly HashSet<IDisposable> m_held = new(comparer: ReferenceEqualityComparer.Instance);
    private bool m_released;

    /// <summary>Initializes a new instance of the <see cref="NativeStorage"/> class.</summary>
    /// <param name="allocator">The native allocator every block is taken from, or <see langword="null"/> for the
    /// process's (<see cref="ProcessAllocator.Current"/>, read here once).</param>
    /// <param name="observer">The byte account the blocks are charged to, or <see langword="null"/> for unmetered
    /// storage.</param>
    public NativeStorage(IAllocator? allocator = null, IAllocationObserver? observer = null) {
        Allocator = (allocator ?? ProcessAllocator.Current);
        Observer = observer;
    }

    /// <summary>Frees every block still registered once the owner is collected without disposing this.</summary>
    ~NativeStorage() => Release();

    /// <summary>Gets the native allocator every block is taken from.</summary>
    public IAllocator Allocator { get; }
    /// <summary>Gets the byte account the blocks are charged to, or <see langword="null"/> for unmetered storage.</summary>
    public IAllocationObserver? Observer { get; }
    /// <summary>Gets how many blocks are registered.</summary>
    public int Count {
        get {
            lock (m_gate) { return m_held.Count; }
        }
    }

    /// <summary>Allocates <paramref name="length"/> zeroed elements this storage frees.</summary>
    /// <typeparam name="T">The unmanaged element.</typeparam>
    /// <param name="length">The buffer's length; not negative.</param>
    /// <param name="capacity">The elements to make room for at once, at least <paramref name="length"/>.</param>
    /// <returns>The buffer, which the owner frees through <see cref="Free"/> when it stops using it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative.</exception>
    /// <exception cref="HostMemoryRefusedException">The account refused the storage; nothing is allocated.</exception>
    /// <exception cref="ObjectDisposedException">The storage was released.</exception>
    public OwnedBuffer<T> Buffer<T>(int length, int capacity = 0) where T : unmanaged {
        ArgumentOutOfRangeException.ThrowIfNegative(value: length);
        var buffer = new OwnedBuffer<T>(allocator: Allocator, capacity: Math.Max(val1: length, val2: capacity), observer: Observer);

        buffer.Resize(clear: true, length: length);
        return Hold(held: buffer);
    }
    /// <summary>Registers a disposable that frees native storage, so this storage frees it with the rest.</summary>
    /// <typeparam name="THeld">The disposable's type.</typeparam>
    /// <param name="held">The disposable, not already registered here or elsewhere.</param>
    /// <returns><paramref name="held"/>.</returns>
    /// <exception cref="ObjectDisposedException">The storage was released; <paramref name="held"/> is disposed before
    /// the throw, so nothing it holds is left without an owner.</exception>
    public THeld Hold<THeld>(THeld held) where THeld : class, IDisposable {
        ArgumentNullException.ThrowIfNull(argument: held);
        lock (m_gate) {
            if (!m_released) {
                _ = m_held.Add(item: held);
                return held;
            }
        }
        held.Dispose();
        throw new ObjectDisposedException(objectName: nameof(NativeStorage));
    }
    /// <summary>Frees one registered block now, after its last borrow has ended. A block not registered here (already
    /// freed, moved away, or <see langword="null"/>) is left alone.</summary>
    /// <param name="held">The block.</param>
    public void Free(IDisposable? held) {
        if (held is null) { return; }
        bool owned;

        lock (m_gate) { owned = m_held.Remove(item: held); }
        if (owned) { held.Dispose(); }
    }
    /// <summary>Hands one registered block to another storage, which frees it from then on: an owner that adopts another
    /// owner's storage moves each block it keeps, and the other owner's release then leaves it alone.</summary>
    /// <param name="held">The block, registered here.</param>
    /// <param name="to">The storage that takes it.</param>
    /// <exception cref="InvalidOperationException"><paramref name="held"/> is not registered here.</exception>
    public void Move(IDisposable held, NativeStorage to) {
        ArgumentNullException.ThrowIfNull(argument: held);
        ArgumentNullException.ThrowIfNull(argument: to);
        if (ReferenceEquals(objA: this, objB: to)) { return; }
        lock (m_gate) {
            if (!m_held.Remove(item: held)) { throw new InvalidOperationException(message: "A block moved between native storages was not registered with the storage it left."); }
        }
        _ = to.Hold(held: held);
    }
    /// <summary>Frees every registered block. Repeated calls do nothing, and a later <see cref="Hold{THeld}"/> refuses.</summary>
    public void Dispose() {
        Release();
        GC.SuppressFinalize(obj: this);
    }

    // Takes every registered block out under the lock and frees each outside it: a block's release reaches its account,
    // which takes its own lock.
    private void Release() {
        IDisposable[] held;

        lock (m_gate) {
            if (m_released) { return; }
            m_released = true;
            held = [.. m_held];
            m_held.Clear();
        }
        foreach (var each in held) { each.Dispose(); }
    }
}
