using Puck.Abstractions.Memory;

namespace Puck.Abstractions.Gpu;

/// <summary>The actual rows and words a strided copy requests, including coarsened run gaps, and its host request bytes.</summary>
/// <param name="Rows">The rows copied after clipping to the row limit.</param>
/// <param name="Words">The uint words copied.</param>
/// <param name="RequestBytes">The header and run-table bytes written to the host-visible request buffer.</param>
public readonly record struct GpuBufferCopyWork(uint Rows, uint Words, uint RequestBytes);

/// <summary>Copies selected rows between differently strided GPU buffers through the shared region-copy pipeline.
/// Each frame slot and recording has independent request storage and descriptors. The caller retires a slot before
/// reusing it, records each recording at most once per submission, and orders source/destination accesses with its
/// buffers' readers and writers. This helper owns neither the pipeline nor the copied buffers and records no barriers.</summary>
public sealed class GpuBufferStridedCopy : IDisposable {
    private const int RequestWords = (GpuRegion.CopyHeaderWords + (2 * GpuRegion.MaxCopyRuns));
    private readonly GpuCopyRequests m_requests;
    private readonly uint[] m_words = new uint[RequestWords];
    // A scatter's request (RecordScatter), grown to the most rows one has copied.
    private uint[] m_scatter = [];
    private bool m_disposed;

    /// <summary>Creates request buffers and reserves sets for every frame slot and independent recording.</summary>
    /// <param name="buffers">The buffer factory.</param>
    /// <param name="bindings">The descriptor service.</param>
    /// <param name="recorder">The command recorder.</param>
    /// <param name="pipeline">The shared pipeline described by <see cref="GpuRegion.CopyPipeline"/>.</param>
    /// <param name="frameSlotCount">The fenced frame slots; positive.</param>
    /// <param name="recordingCount">Independent recordings in each slot; positive.</param>
    /// <param name="name">The owner's object name.</param>
    public GpuBufferStridedCopy(IGpuBufferFactory buffers, IGpuBindings bindings, IGpuRecorder recorder, IGpuComputePipeline pipeline,
        int frameSlotCount, int recordingCount, in GpuObjectName name) {
        ArgumentNullException.ThrowIfNull(buffers);
        ArgumentNullException.ThrowIfNull(bindings);
        ArgumentNullException.ThrowIfNull(recorder);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameSlotCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(recordingCount);
        var names = new GpuObjectName[recordingCount];

        for (var recording = 0; recording < recordingCount; recording++) {
            names[recording] = (name.IsEmpty ? default : new GpuObjectName(owner: name.Owner!, part: name.Part!,
                detail: string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name.Detail ?? "copy"} request {recording}")));
        }
        m_requests = new GpuCopyRequests(bindings: bindings, buffers: buffers, name: in name, names: names, pipeline: pipeline, recorder: recorder,
            requestWords: RequestWords, slotCount: frameSlotCount);
    }

    /// <summary>Gets the actual host-visible request allocations. The caller accounts its descriptors separately.</summary>
    public GpuMemoryBytes OwnedBytes => new(DeviceLocal: 0, HostVisible: m_requests.RequestBytes);

    /// <summary>Returns the descriptors reserved by a recorder with these frame-slot and recording counts.</summary>
    /// <param name="frameSlotCount">The fenced frame slots; positive.</param>
    /// <param name="recordingCount">Independent recordings in each slot; positive.</param>
    /// <returns>The pool's required sizes.</returns>
    public static GpuDescriptorPoolSizes PoolSizes(int frameSlotCount, int recordingCount) =>
        GpuRegionCopyPool.SizesOf(regionCount: recordingCount, slotCount: frameSlotCount);

    /// <summary>Records a bit-exact gather of row runs. Runs name absolute row indices, clipped to the exclusive
    /// row limit. Source and destination must be distinct buffers; strides are at least the copied row width.</summary>
    /// <param name="commandBuffer">The recording command buffer.</param>
    /// <param name="slot">A frame slot whose previous users have retired.</param>
    /// <param name="recording">An independent recording within the slot, used at most once per submission.</param>
    /// <param name="source">The source storage buffer.</param>
    /// <param name="destination">The destination storage buffer.</param>
    /// <param name="rows">Sorted disjoint row runs, including any conservatively coarsened gaps.</param>
    /// <param name="rowWords">The uint words copied from each row; positive.</param>
    /// <param name="sourceStrideWords">The source row stride in uint words.</param>
    /// <param name="destinationStrideWords">The destination row stride in uint words.</param>
    /// <param name="rowLimit">The exclusive row limit.</param>
    /// <param name="sourceBaseWord">The source's first row word.</param>
    /// <param name="destinationBaseWord">The destination's first row word.</param>
    /// <returns>The actual copied rows/words and host request bytes, zero for no work.</returns>
    public GpuBufferCopyWork Record(nint commandBuffer, int slot, int recording, IGpuBuffer source, IGpuBuffer destination,
        GpuUploadRuns rows, uint rowWords, uint sourceStrideWords, uint destinationStrideWords, uint rowLimit,
        uint sourceBaseWord = 0, uint destinationBaseWord = 0) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentOutOfRangeException.ThrowIfZero(rowWords);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceStrideWords, rowWords);
        ArgumentOutOfRangeException.ThrowIfLessThan(destinationStrideWords, rowWords);
        _ = m_requests.RequestOf(slot: slot, recording: recording);
        if ((rows.Count == 0) || (rowLimit == 0)) { return default; }
        if (source.BufferHandle == destination.BufferHandle) { throw new ArgumentException(message: "A strided copy requires distinct source and destination storage.", paramName: nameof(destination)); }

        var runCount = 0;
        var copiedRows = 0U;
        var copiedWords = 0U;
        var lastRowEnd = 0U;

        for (var run = 0; run < rows.Count; run++) {
            var start = rows.Start(run);
            ArgumentOutOfRangeException.ThrowIfNegative(start);
            if (((uint)start) >= rowLimit) { break; }
            var end = ((uint)Math.Min((ulong)rowLimit, ((ulong)start + ((uint)rows.Length(run)))));
            var length = (end - ((uint)start));
            if (runCount == GpuRegion.MaxCopyRuns) { throw new ArgumentException(message: "A strided request exceeds the shared copy run capacity.", paramName: nameof(rows)); }
            m_words[(GpuRegion.CopyHeaderWords + (2 * runCount))] = checked((((uint)start) * rowWords));
            m_words[(GpuRegion.CopyHeaderWords + (2 * runCount) + 1)] = copiedWords;
            copiedRows = checked((copiedRows + length));
            copiedWords = checked((copiedWords + checked((length * rowWords))));
            lastRowEnd = end;
            runCount++;
        }
        if (runCount == 0) { return default; }
        if (copiedWords > (GpuRegion.MaxByteCount / sizeof(uint))) {
            throw new ArgumentOutOfRangeException(paramName: nameof(rows), message: "The strided request exceeds the shared copy kernel's word domain.");
        }
        RequireExtent(source, sourceBaseWord, sourceStrideWords, rowWords, lastRowEnd);
        RequireExtent(destination, destinationBaseWord, destinationStrideWords, rowWords, lastRowEnd);
        m_words[0] = copiedWords;
        m_words[1] = ((uint)runCount);
        m_words[2] = sourceBaseWord;
        m_words[3] = destinationBaseWord;
        m_words[4] = rowWords;
        m_words[5] = sourceStrideWords;
        m_words[6] = destinationStrideWords;
        var requestWords = (GpuRegion.CopyHeaderWords + (2 * runCount));
        m_requests.Record(commandBuffer: commandBuffer, destination: destination, recording: recording, request: m_words.AsSpan(0, requestWords), slot: slot, source: source);
        return new GpuBufferCopyWork(Rows: copiedRows, Words: copiedWords, RequestBytes: checked((((uint)requestWords) * sizeof(uint))));
    }

    /// <summary>Records a bit-exact scatter of rows in one dispatch: the source's row <c>i</c> to the destination's row
    /// <c>destinationRows[i]</c>, <paramref name="rowWords"/> words each, skipping a row whose destination is negative.
    /// Rows go to their destinations in any order; two rows that name one destination row leave either's words there.
    /// The request holds three words a copied row, in a request buffer the slot's recording grows to fit.</summary>
    /// <param name="commandBuffer">The recording command buffer.</param>
    /// <param name="slot">A frame slot whose previous users have retired.</param>
    /// <param name="recording">An independent recording within the slot, used at most once per submission.</param>
    /// <param name="source">The source storage buffer.</param>
    /// <param name="destination">The destination storage buffer; distinct from <paramref name="source"/>.</param>
    /// <param name="destinationRows">The destination row of each source row, in source row order; negative for none.</param>
    /// <param name="rowWords">The uint words copied from each row; positive.</param>
    /// <param name="sourceStrideWords">The source row stride in uint words; at least <paramref name="rowWords"/>.</param>
    /// <param name="destinationStrideWords">The destination row stride in uint words; at least <paramref name="rowWords"/>.</param>
    /// <param name="sourceBaseWord">The source's first row word.</param>
    /// <param name="destinationBaseWord">The destination's first row word.</param>
    /// <returns>The copied rows and words and the host request bytes, zero for no work.</returns>
    /// <exception cref="ObjectDisposedException">The copy was disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="destination"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="rowWords"/> is zero, a stride is less than it, a row
    /// lies past its buffer or the copy kernel's word range, or <paramref name="slot"/> or <paramref name="recording"/> is
    /// out of range.</exception>
    /// <exception cref="ArgumentException"><paramref name="source"/> and <paramref name="destination"/> are one buffer.</exception>
    public GpuBufferCopyWork RecordScatter(nint commandBuffer, int slot, int recording, IGpuBuffer source, IGpuBuffer destination,
        ReadOnlySpan<int> destinationRows, uint rowWords, uint sourceStrideWords, uint destinationStrideWords,
        uint sourceBaseWord = 0, uint destinationBaseWord = 0) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfZero(rowWords);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceStrideWords, rowWords);
        ArgumentOutOfRangeException.ThrowIfLessThan(destinationStrideWords, rowWords);
        _ = m_requests.RequestOf(slot: slot, recording: recording);
        if (ReferenceEquals(objA: source, objB: destination)) { throw new ArgumentException(message: "A scatter requires distinct source and destination storage.", paramName: nameof(destination)); }

        var runs = 0;

        foreach (var row in destinationRows) { runs += ((row >= 0) ? 1 : 0); }
        if (runs == 0) { return default; }

        var words = checked(GpuRegion.CopyHeaderWords + (3 * runs));

        ArrayCapacity.EnsureLength(ref m_scatter, words);

        var sources = (GpuRegion.CopyHeaderWords + (2 * runs));
        var run = 0;
        var copied = 0U;
        var lastRow = 0;

        // Gather mode with each row a run: its destination word and first thread, then its source word.
        for (var row = 0; (row < destinationRows.Length); row++) {
            var to = destinationRows[row];

            if (to < 0) { continue; }
            lastRow = Math.Max(val1: lastRow, val2: to);
            m_scatter[(GpuRegion.CopyHeaderWords + (2 * run))] = checked(((uint)to) * destinationStrideWords);
            m_scatter[(GpuRegion.CopyHeaderWords + (2 * run) + 1)] = copied;
            m_scatter[(sources + run)] = checked(((uint)row) * sourceStrideWords);
            copied = checked(copied + rowWords);
            run++;
        }
        if (copied > (GpuRegion.MaxByteCount / sizeof(uint))) {
            throw new ArgumentOutOfRangeException(paramName: nameof(destinationRows), message: "The scatter exceeds the shared copy kernel's word domain.");
        }
        RequireExtent(source, sourceBaseWord, sourceStrideWords, rowWords, ((uint)destinationRows.Length));
        RequireExtent(destination, destinationBaseWord, destinationStrideWords, rowWords, (((uint)lastRow) + 1U));
        m_scatter[0] = copied;
        m_scatter[1] = ((uint)runs);
        m_scatter[2] = sourceBaseWord;
        m_scatter[3] = destinationBaseWord;
        m_scatter[4] = 0U;
        m_scatter[5] = GpuRegion.CopyGatherMode;
        m_scatter[6] = 0U;
        m_requests.Record(commandBuffer: commandBuffer, destination: destination, recording: recording, request: m_scatter.AsSpan(0, words), slot: slot, source: source);
        return new GpuBufferCopyWork(Rows: ((uint)runs), Words: copied, RequestBytes: checked(((uint)words) * sizeof(uint)));
    }

    private static void RequireExtent(IGpuBuffer buffer, uint baseWord, uint stride, uint width, uint rowEnd) {
        var end = (((ulong)baseWord) + (((ulong)(rowEnd - 1)) * stride) + width);
        if ((end > (buffer.SizeBytes / sizeof(uint))) || (end > ((ulong)(GpuRegion.MaxByteCount / sizeof(uint))))) {
            throw new ArgumentOutOfRangeException(paramName: nameof(buffer), message: "The strided copy exceeds its buffer or the shared copy word-address range.");
        }
    }

    /// <summary>Releases the private requests and descriptor pool after all submitted users have retired.</summary>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        m_requests.Dispose();
    }
}
