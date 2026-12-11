using System.Runtime.InteropServices;
using Puck.Abstractions.Memory;

namespace Puck.SignedDistance;

// A composed world's program runs to millions of words and hundreds of thousands of instructions, rebuilt whenever its
// field moves; held in managed arrays, each build left tens of megabytes on the large object heap that only a gen2
// collection takes back, between long-lived arrays that kept its regions open. A program built with a storage
// (SdfProgramStorage) holds them in native blocks instead, owned by claims.
//
// Invariant: a program that owns native storage is read (its field words, its appearance section, its instructions and
// every analysis that walks them) only while a claim on it stands, and its last release frees that storage. The program's
// maker holds its first claim. Every holder that keeps the program past the call that handed it over and reads its storage
// later, or on another thread, takes its claim at one door, Exchange, which claims the program it is handed before it
// releases the one it held. A reference kept only to compare identity (ReferenceEquals, SharesField) or to read what stays
// managed (the instances, the appearance, the counts, the bounds, the sampled fields) takes no claim: none of those read
// the freed storage. The holders are named in docs/plans/open-items.md's residency packet and in each holder's own field.
//
// Lazy packing invariant: the GPU's packed field words (FieldStorage.m_packed) and appearance section (m_packedAppearance)
// are built at most once per derivation/program on first read of what the GPU needs, written whole into local storage
// before publication through LazyInitializer.EnsureInitialized, and never mutate InstructionRows. Programs read only on
// the CPU never allocate or pack either section.
//
// Enforced: the storage is reached only through PackedWords, InstructionRows and AppearanceSection, which read it through
// its OwnedBuffer, whose guard throws ObjectDisposedException once the last claim freed it; a holder that skipped its claim
// fails loudly on the thread that reads after the release. Where it stops: a read on one thread that races the last
// release on another is past that guard, which is why every holder that reads across threads claims; no type makes a
// holder claim.
public sealed partial class SdfProgram {
    // The claims on this program's own storage (its appearance section) and its claim on the field's (m_storage). A
    // managed program's claims are never counted: it holds nothing a release could free.
    private ClaimCount m_claims = new(claims: 1);
    // The lazily packed appearance section (ShadingWords), built at most once per program on first read.
    private PackedAppearance? m_packedAppearance;
    private object? m_appearanceLock;

    /// <summary>Gets whether the program holds its words, appearance section and instructions in native storage its claims
    /// own (<see cref="Acquire"/>, <see cref="Release"/>), which its last release frees; a program built without a storage
    /// holds managed arrays and needs no release.</summary>
    public bool OwnsNativeStorage => m_storage.Native;

    /// <summary>Takes a claim on the program's storage, so it stays readable until the claim is released. A managed program
    /// takes none.</summary>
    /// <returns>This program.</returns>
    /// <exception cref="ObjectDisposedException">The program owns native storage and its last claim was released.</exception>
    public SdfProgram Acquire() {
        if (m_storage.Native) { m_claims.Acquire(owner: this); }
        return this;
    }
    /// <summary>Takes a claim unless the program's last one was already released: a holder that names the program without
    /// a claim of its own (a reference kept for identity) takes one this way before it reads the storage.</summary>
    /// <returns><see langword="true"/> when the claim was taken, or the program is managed; <see langword="false"/> when
    /// its storage is gone.</returns>
    public bool TryAcquire() => (!m_storage.Native || m_claims.TryAcquire());
    /// <summary>Releases one claim; the last frees the appearance section and the program's claim on its field's storage,
    /// which the last program sharing the field frees. A managed program releases nothing.</summary>
    /// <exception cref="InvalidOperationException">More claims were released than taken.</exception>
    public void Release() {
        if (!m_storage.Native || !m_claims.Release()) { return; }
        Volatile.Read(location: ref m_packedAppearance)?.OwnedWords?.Dispose();
        m_storage.Release();
    }
    /// <summary>Swaps a holder's claim: claims <paramref name="next"/>, then releases the program
    /// <paramref name="held"/> named, so a program both name keeps its storage throughout. The one door through which a
    /// holder that reads a program's storage after the call that handed it over keeps that program.</summary>
    /// <param name="held">The holder's field, which names <paramref name="next"/> afterward.</param>
    /// <param name="next">The program the holder keeps now, or <see langword="null"/> to keep none.</param>
    /// <exception cref="ObjectDisposedException"><paramref name="next"/> owns native storage and its last claim was
    /// released; <paramref name="held"/> is left as it was.</exception>
    public static void Exchange(ref SdfProgram? held, SdfProgram? next) {
        if (ReferenceEquals(objA: held, objB: next)) { return; }
        _ = next?.Acquire();

        var previous = held;

        held = next;
        previous?.Release();
    }

    // The field's words, packed lazily on first GPU read and published whole; readable only under a claim on a native program.
    private ReadOnlySpan<uint> PackedWords => m_storage.EnsurePacked(owner: this).Words.Span;
    // The instructions, patched by AnalyzeLipschitz in the constructor alone and immutable thereafter; readable only under
    // a claim on a native program.
    private Span<SdfInstruction> InstructionRows => m_storage.Instructions.Span;

    // The packed field and where it put each instruction (null where rows are the indices) and each directory segment:
    // the readers that name a record by its index (SdfProgram.Inspection.cs) find its words through these.
    private sealed class PackedField(OwnedBuffer<uint>? ownedWords, Memory<uint> words, int wordCount, int materialOffsetVectors, int[]? rows, (int Row, int First, int End)[] directory) {
        public OwnedBuffer<uint>? OwnedWords { get; } = ownedWords;
        public Memory<uint> Words { get; } = words;
        public int WordCount { get; } = wordCount;
        public int MaterialOffsetVectors { get; } = materialOffsetVectors;
        public (int Row, int First, int End)[] Directory { get; } = directory;

        public int Row(int instruction) => ((rows is null) ? instruction : rows[instruction]);
    }

    private sealed class PackedAppearance(OwnedBuffer<uint>? ownedWords, Memory<uint> words) {
        public OwnedBuffer<uint>? OwnedWords { get; } = ownedWords;
        public Memory<uint> Words { get; } = words;
    }

    // The field derivation's storage: the instructions the constructor snapshotted and patched, and the GPU words packed
    // from them on first read, shared by every program that takes the derivation with another appearance (WithAppearance),
    // each holding one claim on it, so the last of them frees it. Managed arrays when the program was built without a storage.
    private sealed class FieldStorage {
        private readonly SdfProgramStorage? m_native;
        private readonly OwnedBuffer<SdfInstruction>? m_ownedInstructions;
        private PackedField? m_packed;
        private object? m_packLock;
        private ClaimCount m_claims = new(claims: 1);

        // Snapshots the instructions, natively when a storage is named.
        public FieldStorage(IReadOnlyList<SdfInstruction> instructions, SdfProgramStorage? storage) {
            m_native = storage;
            if (storage is null) {
                Instructions = (SdfInstruction[])[.. instructions];
                return;
            }

            m_ownedInstructions = OwnedBuffer<SdfInstruction>.OfLength(allocator: storage.Allocator, clear: false, length: instructions.Count, observer: storage.Observer);
            var destination = m_ownedInstructions.GetSpan();

            switch (instructions) {
                case List<SdfInstruction> list: CollectionsMarshal.AsSpan(list: list).CopyTo(destination: destination); break;
                case SdfInstruction[] array: array.CopyTo(destination: destination); break;
                default:
                    for (var index = 0; (index < destination.Length); index++) { destination[index] = instructions[index]; }
                    break;
            }
            Instructions = m_ownedInstructions.Memory;
        }

        public Memory<SdfInstruction> Instructions { get; }
        public bool Native => (m_native is not null);

        // Returns the packed field words, packing at most once per FieldStorage across concurrent readers and
        // WithAppearance clones. LazyInitializer carries no trimming demand on PackedField.
        public PackedField EnsurePacked(SdfProgram owner) =>
            (Volatile.Read(location: ref m_packed) ?? EnsurePackedSlow(owner: owner));

        private PackedField EnsurePackedSlow(SdfProgram owner) =>
            LazyInitializer.EnsureInitialized(target: ref m_packed, syncLock: ref m_packLock, valueFactory: () => owner.PackField(storage: this));

        // Allocates a zeroed word buffer for packing: native when a storage is named, managed otherwise.
        public (OwnedBuffer<uint>? Owned, Memory<uint> Memory) AllocateWords(int count) {
            if (m_native is not { } storage) {
                return (null, new uint[count]);
            }

            var owned = OwnedBuffer<uint>.OfLength(allocator: storage.Allocator, clear: true, length: count, observer: storage.Observer);

            return (owned, owned.Memory);
        }
        // A zeroed block of the same allocator and observer, owned by the caller, or null for a managed storage.
        public OwnedBuffer<T>? NewBlock<T>(int length) where T : unmanaged =>
            ((m_native is { } storage) ? OwnedBuffer<T>.OfLength(allocator: storage.Allocator, clear: true, length: length, observer: storage.Observer) : null);
        // Charges managed bytes the build holds only while it runs (the graph's instruction rows the field is snapshotted
        // from, the rigid plan's leaves) to the storage's owner until the returned charge is disposed, so a census at the
        // build's peak names them; an unmetered or managed storage charges nothing.
        public TransientCharge ChargeTransient(long bytes) {
            var observer = m_native?.Observer;

            observer?.Change(bytes: bytes, backing: MemoryBacking.Managed);
            return new(observer: observer, bytes: bytes);
        }
        public readonly struct TransientCharge(IAllocationObserver? observer, long bytes) : IDisposable {
            public void Dispose() => observer?.Change(bytes: -bytes, backing: MemoryBacking.Managed);
        }
        public void Acquire() => m_claims.Acquire(owner: this);
        public void Release() {
            if (!m_claims.Release()) { return; }
            Volatile.Read(location: ref m_packed)?.OwnedWords?.Dispose();
            m_ownedInstructions?.Dispose();
        }
    }
}
