using Puck.Abstractions.Memory;

namespace Puck.SignedDistance.Baking;

/// <summary>The geometry operations a sampled lattice can submit while stepping.</summary>
public enum SdfGeometryKind {
    /// <summary>One owned sign mask in, crossed corners and edge starts out.</summary>
    Crossings,
    /// <summary>One local patch in and its regularized dual vertex out.</summary>
    Contour,
}

/// <summary>One lattice's producer of bounded geometry dispatches. The iterator owns both stores from
/// <see cref="Begin"/> through consumption or cancellation and may suspend while packing a packet.</summary>
public sealed class SdfGeometryPackets(IAllocator? allocator = null, IAllocationObserver? observer = null) {
    /// <summary>The largest crossing selection. One dispatch has at most 1,024 groups of 64 lanes.</summary>
    public const int MaxRows = 65536;
    /// <summary>Smaller packets bound the local patch input's peak and the service's copy size.</summary>
    public const int MaxContourRows = 8192;
    /// <summary>Compares one dual vertex with the CPU solve. A returned patch defers to that solve in full.</summary>
    /// <param name="input">The 32-word packet row with the cell scale and local crossing planes.</param>
    /// <param name="output">The four-word device row with a cell-local vertex and its disposition.</param>
    /// <returns>Position error in world metres, or positive infinity for a malformed geometry answer.</returns>
    public static double ContourError(ReadOnlySpan<uint> input, ReadOnlySpan<uint> output) =>
        SdfDualContouring.ContourError(input, output);

    /// <summary>The dispatch awaiting the host. Resume the iterator only after answering it.</summary>
    public Packet? Pending { get; private set; }

    /// <summary>Allocates the next packet under the lattice owner's charge.</summary>
    public Packet Begin(SdfGeometryKind kind, int rows) {
        if (Pending is not null) { throw new InvalidOperationException("The previous geometry packet still awaits an answer."); }
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, kind == SdfGeometryKind.Crossings ? MaxRows : MaxContourRows);
        return new(this, kind, rows, allocator, observer);
    }

    /// <summary>The number of packed 32-bit words per input and output row.</summary>
    public static (int Input, int Output) Width(SdfGeometryKind kind) => kind switch {
        SdfGeometryKind.Crossings => (1, 1),
        SdfGeometryKind.Contour => (32, 4),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Bytes of native input and output for the given count.</summary>
    public static long Bytes(SdfGeometryKind kind, int rows) {
        var (input, output) = Width(kind);
        return (long)(input + output) * sizeof(uint) * rows;
    }

    /// <summary>A transfer owned by one resumable iterator.</summary>
    public sealed class Packet : IDisposable {
        private readonly SdfGeometryPackets m_owner;
        private readonly OwnedBuffer<uint> m_input;
        private readonly OwnedBuffer<uint> m_output;
        private bool m_submitted;

        internal Packet(SdfGeometryPackets owner, SdfGeometryKind kind, int rows, IAllocator? allocator, IAllocationObserver? observer) {
            (m_owner, Kind, Rows) = (owner, kind, rows);
            var (input, output) = Width(kind);
            m_input = OwnedBuffer<uint>.OfLength(length: input * rows, allocator: allocator, observer: observer, clear: false);
            try {
                m_output = OwnedBuffer<uint>.OfLength(length: output * rows, allocator: allocator, observer: observer, clear: false);
            } catch {
                m_input.Dispose();
                throw;
            }
        }

        /// <summary>The operation to perform.</summary>
        public SdfGeometryKind Kind { get; }
        /// <summary>The number of active lanes, excluding alignment padding.</summary>
        public int Rows { get; private set; }
        /// <summary>Input words, written once by the producer before submission.</summary>
        public Memory<uint> Input => m_input.Memory;
        /// <summary>Output words written by the host and consumed once by the producer.</summary>
        public Memory<uint> Output => m_output.Memory;

        /// <summary>Suspends the caller at the next resume point until a host supplies the answer.</summary>
        public void Submit() => Submit(Rows);

        // A contour packet reserves one lane per patch but fills only a prefix. Keep the full native
        // reservation charged until disposal. Upload, readback, capture and replay see the same prefix.
        internal void Submit(int rows) {
            if (m_submitted || m_owner.Pending is not null) { throw new InvalidOperationException("A geometry packet can be submitted once."); }
            ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, Rows);
            if (rows != Rows) {
                var (input, output) = Width(Kind);
                m_input.Resize(rows * input, clear: false);
                m_output.Resize(rows * output, clear: false);
                Rows = rows;
            }
            m_submitted = true;
            m_owner.Pending = this;
        }

        /// <summary>Hands the completed output back to the suspended iterator.</summary>
        public void Answer() {
            if (m_owner.Pending != this) { throw new InvalidOperationException("The packet is not awaiting an answer."); }
            m_owner.Pending = null;
        }

        /// <inheritdoc/>
        public void Dispose() {
            if (m_owner.Pending == this) { m_owner.Pending = null; }
            m_output.Dispose();
            m_input.Dispose();
        }
    }
}
