using System.Buffers.Binary;
using System.Numerics;
using Puck.Shaders;
using Puck.SignedDistance.Illumination;

namespace Puck.SdfVm;

// Copies a pick's or an inspector's one visibility record's first six words, a frame slot's readback buffer
// (RenderGraphSlotReadback), against the request it was prepared for. Every record of the render extent is stamped with the
// mesh target's row epoch. A copy is read only once the node proves its slot complete, which precedes the next copy into that
// slot's buffer; a copy that never reached a submission ends unanswered, so its request records again.
internal sealed class SdfWorldPickReadback : IRenderGraphSlotObserver, IDisposable {
    // Words 0 to 3 are the ray parameter, the identity, the material and the triangle (sdf-visibility.hlsli); words 4 and 5
    // are the draw's frame slot and the surface normal an inspector reads.
    private const int RecordBytes = 24;
    private const int NormalOffset = 20;

    private readonly SdfWorldPicker m_picker;
    private readonly RenderGraphSlotReadback<SdfPickResult> m_readback;

    private bool m_disposed;

    public SdfWorldPickReadback(SdfWorldPicker picker, RenderGraphPackageRecorderContext context) {
        m_picker = picker;
        m_readback = new RenderGraphSlotReadback<SdfPickResult>(
            complete: (bytes, request) => m_picker.Complete(readback: this, result: Answer(bytes: bytes, request: request)),
            context: context,
            detail: "pick",
            discard: _ => m_picker.Complete(readback: this, result: null),
            sizeBytes: RecordBytes
        );
        picker.Attach(readback: this);
    }

    public ulong ReadbackBytes => m_readback.ReadbackBytes;

    public void Prepare(int slot, uint width, uint height, SdfFrame frame, ReadOnlySpan<int> heldVolumes, string visibility, SdfReprojectionView sample, long cut, SdfMeshRowStamp rowStamp) {
        // The slot's last request was prepared but its copy never recorded: it records again, before the picker hands out
        // the next one.
        m_readback.Withdraw(slot: slot);
        if (!m_picker.Take(cut: cut, frame: frame, heldVolumes: heldVolumes, height: height, readback: this, request: out var request, rowStamp: rowStamp, sample: sample, width: width)) {
            return;
        }
        m_readback.Prepare(slot: slot, version: visibility, state: request,
            sourceOffsetBytes: (((((ulong)request.Y) * request.Width) + request.X) * SdfWorldPackage.VisibilityRecordByteLength));
    }
    // Takes the slot's prepared copy, once, capturing it with the recording.
    public bool Take(int slot, out RenderGraphBufferReadback readback) => m_readback.Take(slot: slot, readback: out readback);
    public void Submitted(int slot) => m_readback.Submitted(slot: slot);
    public void Completed(int slot) => m_readback.Completed(slot: slot);
    public void Abandoned(int slot) => m_readback.Abandoned(slot: slot);
    public void Dispose() {
        if (m_disposed) {
            return;
        }
        m_disposed = true;
        m_picker.Detach(readback: this);
        m_readback.Dispose();
    }

    private static SdfPickResult Answer(ReadOnlySpan<byte> bytes, SdfPickResult request) {
        var identity = BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[4..]);
        var normal = (((identity != 0) && (request.Sample is not null))
            ? DecodeNormal(packed: BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[NormalOffset..]))
            : (0.0, 0.0, 0.0));

        return request with {
            Distance = BitConverter.Int32BitsToSingle(value: BinaryPrimitives.ReadInt32LittleEndian(source: bytes)),
            Identity = request.RowStamp.Original(identity),
            Material = ((int)(BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[8..]) & SdfVisibility.MaterialMask)),
            Normal = new Vector3(x: ((float)normal.Item1), y: ((float)normal.Item2), z: ((float)normal.Item3)),
        };
    }
    // The visibility record's normal word (SdfVisibility.NormalBits): two signed-normalized octahedral
    // coordinates unpacked and decoded through SdfOctahedral, the C# statement of the kernels' sdfOctDecode. The reserved
    // pair (SdfVisibility.ZeroNormal) means no normal and decodes as zero.
    private static (double X, double Y, double Z) DecodeNormal(uint packed) {
        if (packed == SdfVisibility.ZeroNormal) {
            return (0.0, 0.0, 0.0);
        }

        var normal = SdfOctahedral.UnpackSigned(
            bits: SdfVisibility.NormalBits,
            word: packed
        );

        return (normal.X, normal.Y, normal.Z);
    }
}
