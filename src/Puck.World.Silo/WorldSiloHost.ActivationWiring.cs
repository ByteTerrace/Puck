using Puck.World.Server;
using Puck.World.Addons;

namespace Puck.World.Silo;

public sealed partial class WorldSiloHost {
    // The shared activation tail every construction path (fresh or FromCheckpoint) runs once a server exists:
    // neighbours, the pipeline-source reader and its boot bind check, the closed-group rewind constraint, and the
    // addon host attachment. Every refused or failed wiring releases its owned activation resources.
    private bool TryFinishActivationWiring(WorldAuthorityIdentity identity, WorldServer server, IWorldNeighbourResolver? neighbours, WorldAdjacencyFields adjacencies, WorldMachineHost machines) {
        var success = false;

        try {
            server.Neighbours = neighbours;
            // Whether or not the silo's pool has workers, a reload's reconstruction, merge and validation read only what
            // its submission captured: they run on the thread pool, never on the row's step thread, at every count.
            server.PreparesRebuildsOffTick = true;

            // A hosted world's definition arrives from cloud storage, never a local file, so it has no document
            // directory: an absolute source reads, and a relative one is refused by name (WorldDocumentPaths). Attached
            // either way, so the boot bind check below runs and an override names its real refusal rather than
            // SourcesUnattached.
            server.PipelineSources = new WorldPipelineSources(documentDirectory: server.Definition.DocumentDirectory);

            // The same boot check WorldPostBuildWiring runs for the desktop host, run here for the activated document:
            // a views.graphs row naming a bad override value is refused by name at activation rather than only when
            // a live commit or a graph install eventually reaches it.
            if (!server.TryBindPipelineRows(reason: out var pipelineReason)) {
                RefuseActivation(row: RowKey(identity: identity), reason: $"pipeline {pipelineReason}");
                return false;
            }
            // The group's worlds, the issuer whose players it admits as guests (a silo with no issuer admits none), and
            // how much of each row's crossing ledger those guests may hold.
            if (ClosedGroupRewind) {
                server.ConstrainTransferAuthorities(boundary: new WorldTransferBoundary(
                    contains: ContainsRewindAuthority,
                    guestIssuer: m_issuer?.Domain,
                    guestKeys: m_guestKeys,
                    guestKeysPerSession: m_guestKeysPerSession
                ));
            }
            // The desktop host uses this same mount transaction. Attachment also restores the checkpoint's guest image
            // before journal-tail replay or admission can observe the activation.
            if (!WorldAddonRuntime.TryCreate(server.Definition, server, out _, out var addonReason)) {
                RefuseActivation(row: RowKey(identity: identity), reason: $"addon {addonReason}");
                return false;
            }

            success = true;
            return true;
        } catch (Exception error) when ((error is InvalidOperationException or IOException or ArgumentException or System.Text.Json.JsonException)) {
            RefuseActivation(row: RowKey(identity: identity), reason: $"activation wiring: {error.Message}");
            return false;
        } finally {
            if (!success) { server.Addons?.Dispose(); adjacencies.Dispose(); machines.Dispose(); }
        }
    }
}
