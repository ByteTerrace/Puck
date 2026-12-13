using System.Runtime.CompilerServices;
using Puck.Abstractions.Counting;

namespace Puck.Abstractions.Memory;

/// <summary>
/// Working storage one owner borrows and returns while it runs: the buffers a pass would otherwise allocate per call (a
/// list per call, an array per run, a table per node). The owner is one thing that runs one piece of work at a time: a
/// job slot or a partition index (each holds its own context, kept between runs), a state arena's evaluation
/// (<c>StateArena.Scratch</c>), or, for a single-threaded compile or layout pass, the calling thread
/// (<see cref="OfThread"/>). A context is never shared between two things that run at once: it takes no lock and holds no
/// thread-local state of its own.
/// </summary>
/// <remarks>
/// <para>A borrow is a span with a logical length: <see cref="Rent{T}"/> gives a fixed span of zeroed elements, and
/// <see cref="List{T}"/> a list that grows in place. Borrows of one element type nest as a stack, so a call that
/// borrows while its caller holds a borrow gets its own buffer and never writes over the caller's, and each depth keeps
/// its buffer for the next borrow there, grown by doubling: a pass that has run once at its widest allocates nothing
/// afterwards. Every borrow ends in the reverse of the order it was taken, which a <see langword="using"/> declaration
/// guarantees; ending one out of order, or twice, throws.</para>
/// <para>What C# cannot enforce, and this type does not pretend to: a span read from a borrow stays usable after the
/// borrow ends, after a list's growth and after <see cref="Reset"/>, and reads whatever the next borrow at that depth
/// writes. A borrow is a <see langword="ref struct"/>, so it cannot be stored on the heap, captured or held across an
/// <see langword="await"/>, and each borrow checks that it is still open on access. A span taken from either is
/// the caller's to drop before the borrow ends. A result that outlives the pass is copied out (<see
/// cref="ScratchList{T}.ToArray"/>) or built in storage its consumer owns, never kept as a borrow.</para>
/// <para>A context made with an allocator (<see cref="ScratchContext(IAllocator, IAllocationObserver)"/>) keeps the
/// buffers of every element type that holds no reference in native storage charged to its account, which the collector
/// never sees; buffers whose element holds a reference are managed arrays in every context, cleared when a borrow ends,
/// so a kept buffer never holds what it pointed at alive. A native context frees its storage when disposed, or when the
/// collector finds it unreachable (<see cref="NativeStorage"/>). The storage is no part of simulation state: nothing
/// hashes, exports or checkpoints it, and a borrow's contents past what the borrower wrote are unspecified for a list
/// and zero for a rent.</para>
/// </remarks>
public class ScratchContext : IDisposable {
    private static int SlotCount;
    [ThreadStatic] private static ScratchContext? ThreadContext;

    // The storage the native pools take their buffers from and are registered with; null for a managed context.
    private readonly NativeStorage? m_native;
    private object?[] m_pools = new object?[8];
    private WorkCount m_leased;
    private bool m_disposed;

    /// <summary>Initializes a context whose buffers are managed arrays.</summary>
    public ScratchContext() { }
    /// <summary>Initializes a context that keeps the buffers of every element type holding no reference in native
    /// storage, charged to <paramref name="observer"/>; buffers of an element type holding a reference stay
    /// managed.</summary>
    /// <param name="allocator">The native allocator, or <see langword="null"/> for the process's
    /// (<see cref="ProcessAllocator.Current"/>).</param>
    /// <param name="observer">The byte account the native buffers are charged to, or <see langword="null"/> for
    /// unmetered storage.</param>
    public ScratchContext(IAllocator? allocator, IAllocationObserver? observer = null) {
        m_native = new NativeStorage(allocator: allocator, observer: observer);
    }

    private static class Slot<T> {
        public static readonly int Index = (Interlocked.Increment(location: ref SlotCount) - 1);
    }

    /// <summary>The buffers of one element type, one per depth, with each open list's logical length and each depth's
    /// serial, which moves at every borrow so a handle to an ended borrow is told apart from the one open there now. The
    /// buffers are native blocks when the context has a native storage and the element holds no reference, and managed
    /// arrays otherwise.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    internal sealed unsafe class Pool<T> : IResettable, IDisposable {
        private static readonly bool HoldsReferences = RuntimeHelpers.IsReferenceOrContainsReferences<T>();

        // The storage a native pool's blocks come from and are charged to; null for a pool of managed arrays.
        private readonly NativeStorage? m_native;
        private T[]?[] m_arrays = new T[]?[4];
        private nint[] m_blocks = new nint[4];
        private int[] m_capacities = new int[4];
        public int[] Counts = new int[4];
        public int[] Serials = new int[4];
        public int Depth;

        public Pool(NativeStorage? native) {
            m_native = (HoldsReferences ? null : native);
        }

        // Whether the pool's buffers are native blocks.
        public bool Native => (m_native is not null);

        public void RequireOpen(int depth, int serial) =>
            ObjectDisposedException.ThrowIf(condition: ((depth >= Depth) || (Serials[depth] != serial)), instance: this);

        // The whole buffer a depth holds, empty before its first borrow.
        public Span<T> Storage(int depth) => ((m_native is null)
            ? m_arrays[depth].AsSpan()
            : new Span<T>(length: m_capacities[depth], pointer: ((void*)m_blocks[depth])));

        public Span<T> Open(int capacity, out int depth, out int serial) {
            if (Depth == Counts.Length) {
                var widened = (Depth * 2);

                Array.Resize(array: ref m_arrays, newSize: widened);
                Array.Resize(array: ref m_blocks, newSize: widened);
                Array.Resize(array: ref m_capacities, newSize: widened);
                Array.Resize(array: ref Counts, newSize: widened);
                Array.Resize(array: ref Serials, newSize: widened);
            }
            depth = Depth;

            var held = Capacity(depth: depth);

            if (!Holds(depth: depth) || (held < capacity)) {
                Replace(capacity: ArrayCapacity.Grown(current: held, required: capacity), depth: depth);
            }
            serial = ++Serials[depth];
            Counts[depth] = 0;
            Depth++;
            return Storage(depth: depth);
        }
        // Grows a depth's buffer to hold at least `required` elements, keeping its first `keep`, and returns it whole.
        public Span<T> Grow(int depth, int required, int keep) {
            var capacity = ArrayCapacity.Grown(current: Capacity(depth: depth), required: required);

            if (m_native is null) {
                var grown = new T[capacity];

                m_arrays[depth].AsSpan(start: 0, length: keep).CopyTo(destination: grown);
                m_arrays[depth] = grown;
                return grown;
            }
            Reallocate(capacity: capacity, depth: depth);
            return Storage(depth: depth);
        }
        public void Close(int depth, int serial, int written) {
            if ((depth != (Depth - 1)) || (Serials[depth] != serial)) {
                throw new InvalidOperationException(message: $"A scratch borrow of {typeof(T).Name} ended out of order or twice: depth {depth} ended while {Depth} were open.");
            }
            // A buffer that held references must not keep what they pointed at alive until the next borrow.
            if (HoldsReferences) {
                Storage(depth: depth).Slice(start: 0, length: written).Clear();
            }
            Serials[depth]++;
            Depth--;
        }
        public void Reset() {
            for (var depth = 0; (depth < Depth); depth++) {
                if (HoldsReferences) { Storage(depth: depth).Clear(); }
                Serials[depth]++;
            }
            Depth = 0;
        }
        // Ends every open borrow and frees every native block; a managed pool keeps its arrays for the collector.
        public void Dispose() {
            Reset();
            if (m_native is null) { return; }
            for (var depth = 0; (depth < m_blocks.Length); depth++) { FreeBlock(depth: depth); }
        }

        private bool Holds(int depth) => ((m_native is null) ? (m_arrays[depth] is not null) : (m_blocks[depth] != 0));
        private int Capacity(int depth) => ((m_native is null) ? (m_arrays[depth]?.Length ?? 0) : m_capacities[depth]);
        private long BytesOf(int capacity) => checked((((long)capacity) * Unsafe.SizeOf<T>()));
        // Replaces a depth's buffer with one of `capacity` elements, dropping what it held: a native depth frees first,
        // so its peak is one block.
        private void Replace(int depth, int capacity) {
            if (m_native is null) {
                m_arrays[depth] = new T[capacity];
                return;
            }
            FreeBlock(depth: depth);

            var bytes = BytesOf(capacity: capacity);

            m_native.Observer?.Acquire(bytes: bytes, backing: MemoryBacking.NativeAllocator);
            var block = m_native.Allocator.Allocate(size: checked((nuint)bytes));

            if (block is null) {
                m_native.Observer?.Change(backing: MemoryBacking.NativeAllocator, bytes: -bytes);
                throw new OutOfMemoryException(message: $"Cannot allocate {bytes} bytes of {typeof(T).Name} scratch.");
            }
            m_blocks[depth] = ((nint)block);
            m_capacities[depth] = capacity;
        }
        // Grows a native depth's block in place where the allocator can, keeping its contents.
        private void Reallocate(int depth, int capacity) {
            var native = m_native!;
            var bytes = BytesOf(capacity: capacity);
            var before = BytesOf(capacity: m_capacities[depth]);

            native.Observer?.Acquire(bytes: bytes, backing: MemoryBacking.NativeAllocator);
            var block = native.Allocator.Reallocate(newSize: checked((nuint)bytes), ptr: ((void*)m_blocks[depth]));

            if (block is null) {
                native.Observer?.Change(backing: MemoryBacking.NativeAllocator, bytes: -bytes);
                throw new OutOfMemoryException(message: $"Cannot grow {typeof(T).Name} scratch to {bytes} bytes.");
            }
            m_blocks[depth] = ((nint)block);
            m_capacities[depth] = capacity;
            native.Observer?.Change(backing: MemoryBacking.NativeAllocator, bytes: -before);
        }
        private void FreeBlock(int depth) {
            if (m_blocks[depth] == 0) { return; }
            var native = m_native!;
            var bytes = BytesOf(capacity: m_capacities[depth]);

            native.Allocator.Free(ptr: ((void*)m_blocks[depth]));
            m_blocks[depth] = 0;
            m_capacities[depth] = 0;
            native.Observer?.Change(backing: MemoryBacking.NativeAllocator, bytes: -bytes);
        }
    }
    private interface IResettable {
        void Reset();
    }

    /// <summary>Gets the calling thread's context, for a pass that runs to completion on one thread and has no owner to
    /// hold a context (a compile, a layout). Borrows form a stack, so a pass that calls another pass on the same thread
    /// nests correctly. The simulation tick's partitions never use it: each takes the context its partition index owns,
    /// so the parallel tick holds no thread-local state.</summary>
    public static ScratchContext OfThread => (ThreadContext ??= new ScratchContext());

    /// <summary>Gets the running count of elements every borrow has handed out, a load-independent measure of the work
    /// the context served.</summary>
    public long LeasedElements => m_leased.Value;
    /// <summary>Gets whether the buffers of element types holding no reference are native storage.</summary>
    public bool IsNative => (m_native is not null);

    /// <summary>Borrows <paramref name="length"/> zeroed elements.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="length">The element count; zero or less borrows an empty span.</param>
    /// <returns>The borrow, which returns the buffer when disposed.</returns>
    /// <exception cref="ObjectDisposedException">The context is disposed.</exception>
    public Lease<T> Rent<T>(int length) {
        length = Math.Max(val1: 0, val2: length);

        var pool = PoolOf<T>();
        var span = pool.Open(capacity: length, depth: out var depth, serial: out var serial).Slice(start: 0, length: length);

        // A buffer that held references was cleared when its last borrow ended.
        if (!RuntimeHelpers.IsReferenceOrContainsReferences<T>()) { span.Clear(); }
        m_leased.Add(amount: length);
        return new Lease<T>(pool: pool, depth: depth, serial: serial, length: length);
    }
    /// <summary>Borrows an empty list that grows in place.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="capacity">The elements the list holds before it first grows; a caller that knows its bound passes
    /// it, so the list never grows.</param>
    /// <returns>The borrow, which returns the buffer when disposed.</returns>
    /// <exception cref="ObjectDisposedException">The context is disposed.</exception>
    public ScratchList<T> List<T>(int capacity = 0) {
        var pool = PoolOf<T>();

        _ = pool.Open(capacity: Math.Max(val1: 0, val2: capacity), depth: out var depth, serial: out var serial);
        return new ScratchList<T>(pool: pool, depth: depth, serial: serial, owner: this);
    }
    /// <summary>Ends every open borrow, so an owner starts a run from a known state even when its previous run ended by
    /// an exception that a borrow's disposal did not see. Keeps every buffer for the next run. A handle to a borrow this
    /// ended throws on its next access or disposal.</summary>
    public void Reset() {
        foreach (var held in m_pools) {
            if (held is IResettable pool) { pool.Reset(); }
        }
    }
    /// <summary>Ends every open borrow and frees the context's native storage. A handle to a borrow this ended throws on
    /// its next access, and a later borrow throws <see cref="ObjectDisposedException"/>. Repeated calls do nothing.</summary>
    public void Dispose() {
        Dispose(disposing: true);
        GC.SuppressFinalize(obj: this);
    }

    /// <summary>Releases the context's storage.</summary>
    /// <param name="disposing">Whether the call comes from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing) {
        if (m_disposed || !disposing) { return; }
        m_disposed = true;
        Reset();
        m_native?.Dispose();
    }

    internal void CountLeased(int elements) => m_leased.Add(amount: elements);

    private Pool<T> PoolOf<T>() {
        ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
        var index = Slot<T>.Index;

        if (index >= m_pools.Length) {
            Array.Resize(array: ref m_pools, newSize: Math.Max(val1: (index + 1), val2: (m_pools.Length * 2)));
        }

        return Unsafe.As<Pool<T>>(o: (m_pools[index] ??= CreatePool<T>()));
    }
    // A pool whose blocks are native is registered with the context's storage, which frees them with the rest.
    private Pool<T> CreatePool<T>() {
        var pool = new Pool<T>(native: m_native);

        return (pool.Native ? m_native!.Hold(held: pool) : pool);
    }

    /// <summary>One borrowed span of zeroed elements. Disposing it returns the buffer.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    public readonly ref struct Lease<T> {
        private readonly Pool<T>? m_pool;
        private readonly int m_depth;
        private readonly int m_serial;
        private readonly int m_length;

        internal Lease(Pool<T> pool, int depth, int serial, int length) {
            m_pool = pool;
            m_depth = depth;
            m_serial = serial;
            m_length = length;
        }

        /// <summary>Gets the borrowed elements, every one zero when the borrow was taken.</summary>
        /// <exception cref="ObjectDisposedException">The borrow has ended.</exception>
        public Span<T> Span {
            get {
                if (m_pool is not { } pool) { return default; }
                pool.RequireOpen(depth: m_depth, serial: m_serial);
                return pool.Storage(depth: m_depth).Slice(start: 0, length: m_length);
            }
        }

        /// <summary>Returns the buffer.</summary>
        /// <exception cref="InvalidOperationException">A borrow of the same element type taken after this one is still
        /// open, or this borrow already ended.</exception>
        public void Dispose() => m_pool?.Close(depth: m_depth, serial: m_serial, written: m_length);
    }
}

/// <summary>A borrowed list (<see cref="ScratchContext.List{T}"/>): a span whose logical length grows as elements are
/// added, in a buffer the context keeps for the next borrow at its depth. The handle holds no state of its own, so it is
/// passed by value; every access checks the borrow is still open.</summary>
/// <typeparam name="T">The element type.</typeparam>
public readonly ref struct ScratchList<T> {
    private readonly ScratchContext.Pool<T>? m_pool;
    private readonly ScratchContext? m_owner;
    private readonly int m_depth;
    private readonly int m_serial;

    internal ScratchList(ScratchContext.Pool<T> pool, int depth, int serial, ScratchContext owner) {
        m_pool = pool;
        m_depth = depth;
        m_serial = serial;
        m_owner = owner;
    }

    /// <summary>Gets the number of elements the list holds.</summary>
    public int Count => Pool.Counts[m_depth];
    /// <summary>Gets the elements, in the order they were added: a borrow that ends at the list's next growth or end.</summary>
    public Span<T> Span {
        get {
            var pool = Pool;
            return pool.Storage(depth: m_depth).Slice(start: 0, length: pool.Counts[m_depth]);
        }
    }
    /// <summary>Gets an element by reference.</summary>
    /// <param name="index">The element's index, below <see cref="Count"/>.</param>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="Count"/>.</exception>
    public ref T this[int index] => ref Span[index];

    private ScratchContext.Pool<T> Pool {
        get {
            var pool = (m_pool ?? throw new InvalidOperationException(message: "A default scratch list holds no borrow."));

            pool.RequireOpen(depth: m_depth, serial: m_serial);
            return pool;
        }
    }

    /// <summary>Appends an element, growing the buffer when it is full.</summary>
    /// <param name="item">The element.</param>
    public void Add(T item) {
        var pool = Pool;
        var count = pool.Counts[m_depth];
        var buffer = pool.Storage(depth: m_depth);

        if (count == buffer.Length) { buffer = pool.Grow(depth: m_depth, keep: count, required: (count + 1)); }
        buffer[count] = item;
        pool.Counts[m_depth] = (count + 1);
    }
    /// <summary>Appends a run of elements, growing the buffer once when they do not fit.</summary>
    /// <param name="items">The elements, which must not be this list's own storage.</param>
    public void AddRange(scoped ReadOnlySpan<T> items) {
        var pool = Pool;
        var count = pool.Counts[m_depth];
        var buffer = pool.Storage(depth: m_depth);
        var required = (count + items.Length);

        if (required > buffer.Length) { buffer = pool.Grow(depth: m_depth, keep: count, required: required); }
        items.CopyTo(destination: buffer.Slice(start: count));
        pool.Counts[m_depth] = required;
    }
    /// <summary>Extends the list by <paramref name="count"/> elements and returns them to be written: a borrow that ends
    /// at the list's next growth or end. Their contents are unspecified.</summary>
    /// <param name="count">The elements to append, zero or more.</param>
    /// <returns>The appended elements.</returns>
    public Span<T> Append(int count) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: count);

        var pool = Pool;
        var start = pool.Counts[m_depth];
        var buffer = pool.Storage(depth: m_depth);
        var required = (start + count);

        if (required > buffer.Length) { buffer = pool.Grow(depth: m_depth, keep: start, required: required); }
        pool.Counts[m_depth] = required;
        return buffer.Slice(start: start, length: count);
    }
    /// <summary>Shortens the list to its first <paramref name="count"/> elements.</summary>
    /// <param name="count">The elements kept, at most <see cref="Count"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or above <see cref="Count"/>.</exception>
    public void Truncate(int count) {
        var pool = Pool;
        var held = pool.Counts[m_depth];

        ArgumentOutOfRangeException.ThrowIfNegative(value: count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: count, other: held);
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) { pool.Storage(depth: m_depth).Slice(start: count, length: (held - count)).Clear(); }
        pool.Counts[m_depth] = count;
    }
    /// <summary>Removes every element, keeping the buffer.</summary>
    public void Clear() => Truncate(count: 0);
    /// <summary>Copies the elements into a new array, for a result that outlives the borrow.</summary>
    /// <returns>The copy.</returns>
    public T[] ToArray() => Span.ToArray();
    /// <summary>Returns the buffer and ends the borrow.</summary>
    /// <exception cref="InvalidOperationException">A borrow of the same element type taken after this one is still open,
    /// or this borrow already ended.</exception>
    public void Dispose() {
        if (m_pool is not { } pool) { return; }
        var written = (((pool.Serials[m_depth] == m_serial) && (m_depth < pool.Depth)) ? pool.Counts[m_depth] : 0);

        pool.Close(depth: m_depth, serial: m_serial, written: written);
        m_owner!.CountLeased(elements: written);
    }
}
