namespace Puck.Abstractions.Machines;

/// <summary>Optional durable state capability for a machine runtime. Capture includes all accepted work before
/// its barrier. Restore requires an independently created runtime with the same content and configuration,
/// before it is admitted to simulation; callers must discard that runtime if restore fails.</summary>
public interface IMachineCheckpointRuntime {
    /// <summary>Captures owned bytes containing authoritative machine and host pacing state. Unrepresentable
    /// state, a fault, or a closed runtime throws instead of producing a partial checkpoint.</summary>
    /// <returns>An independently owned complete checkpoint image.</returns>
    byte[] CaptureCheckpoint();
    /// <summary>Begins the capture <see cref="CaptureCheckpoint"/> makes, of the state the work accepted before this call
    /// leaves, and returns before it completes where the runtime can: a host keeps stepping the machine meanwhile and
    /// still reads the checkpoint of the moment it asked. A runtime that cannot defer captures now.</summary>
    /// <returns>The completion that answers the checkpoint, or throws as <see cref="CaptureCheckpoint"/> would; called
    /// once, on any thread.</returns>
    Func<byte[]> BeginCaptureCheckpoint() {
        var checkpoint = CaptureCheckpoint();

        return () => checkpoint;
    }
    /// <summary>Restores a captured state after checking its content, configuration, and encoding identity.</summary>
    /// <param name="checkpoint">Owned checkpoint bytes; the runtime does not retain the caller's buffer.</param>
    void RestoreCheckpoint(ReadOnlyMemory<byte> checkpoint);
    /// <summary>Makes every check <see cref="RestoreCheckpoint"/> makes, behind the same accepted work, and changes
    /// nothing. A host restoring several runtimes asks each one first, so a restore it commits never stops partway
    /// on an image a runtime would refuse.</summary>
    /// <param name="checkpoint">The checkpoint bytes a later restore would apply.</param>
    /// <param name="reason">Why the restore would refuse, or empty when it would apply.</param>
    /// <returns>Whether <see cref="RestoreCheckpoint"/> would accept the image now.</returns>
    bool TryValidateCheckpoint(ReadOnlyMemory<byte> checkpoint, out string reason);
}
