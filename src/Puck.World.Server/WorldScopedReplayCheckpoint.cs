using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>A scoped tape's continuation inside an authority checkpoint. The authored program remains in the
/// definition; this holds its derived start, accepted inputs and live tick hashes, never a committed ledger.</summary>
/// <remarks>A recording grows a tick at a time, so its tables are bounded by the server section's byte budget
/// (<see cref="WorldAuthorityCheckpointCodec.MaxServerSectionElements"/>).</remarks>
[WireRecord]
public sealed partial record WorldScopedReplayCheckpoint([WireSent(Cap = WireLimits.MaxStringBytes)] string Name, [WireSent] ArenaScopeSnapshot? Start,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldPopulationEntryCheckpoint> Bodies, [WireSent] ulong StartHash,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<(int Tick, WorldMutation Mutation)> Inputs,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<ulong> Hashes,
    [WireSent] int Cursor, [WireSent] int InputCursor, [WireSent] bool Recording, [WireSent] bool Active, [WireSent] bool Diverged,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<(int Tick, WorldCommand Command)> Commands,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<(int Tick, IntentSubmission Intent)> Intents,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldRuleLatchEntry> RuleGateHeld,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldRuleLatchEntry> InteractionGateHeld,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldRuleGroupEntry> RuleGroups,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<(int Tick, PrivateDrawWord Word)> Words) {
    /// <summary>Returns an owned copy of a continuation: its decoding of its own encoding, so the copy shares no
    /// collection with the scope it came from.</summary>
    /// <param name="scope">The continuation.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="InvalidOperationException">The continuation does not read back as it was written.</exception>
    public static WorldScopedReplayCheckpoint Copy(WorldScopedReplayCheckpoint scope) {
        // Written once into a growing writer and read from its own buffer: no sizing pass and no array copy.
        var writer = new WireWriter();

        Write(value: scope, writer: writer);
        var reader = new WireReader(bytes: writer.WrittenSpan);
        var copy = Read(reader: ref reader);

        if (!reader.TryFinish(failure: out var failure)) { throw new InvalidOperationException(message: failure.ToString()); }
        return copy;
    }
    /// <summary>Returns the digest of a continuation's starting image: its start, its bodies and its rule progress.
    /// Computed only when a starting image is captured or admitted; the runtime owns the copied image, so this covers
    /// the stored continuation without encoding it every tick.</summary>
    /// <param name="scope">The continuation.</param>
    /// <returns>The digest.</returns>
    public static ulong StartDigest(WorldScopedReplayCheckpoint scope) {
        ArgumentNullException.ThrowIfNull(argument: scope);
        return StartImage.Digest(scratch: new WireWriter(), value: new StartImage(Bodies: scope.Bodies, InteractionGateHeld: scope.InteractionGateHeld,
            RuleGateHeld: scope.RuleGateHeld, RuleGroups: scope.RuleGroups, Start: scope.Start));
    }

    [WireRecord]
    private readonly partial record struct StartImage([WireSent] ArenaScopeSnapshot? Start,
        [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldPopulationEntryCheckpoint> Bodies,
        [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldRuleLatchEntry> RuleGateHeld,
        [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldRuleLatchEntry> InteractionGateHeld,
        [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldRuleGroupEntry> RuleGroups);
}
