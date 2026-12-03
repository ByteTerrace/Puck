using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One rule-edge latch entry on the wire.</summary>
/// <param name="Rule">The rule's name.</param>
/// <param name="Key">The bound cell key's NAME, or the empty string when the binding is a participant index or
/// the rule was evaluated once. The name rather than its ordinal, because a catalog that interned its keys in
/// another order gives the same name another ordinal.</param>
/// <param name="Left">The bound participant index, meaningful only when <paramref name="Key"/> is empty.</param>
/// <param name="Right">The bound pair's right participant index, or -1.</param>
/// <param name="Held">Whether the gate held at the last evaluation.</param>
/// <param name="LeftGeneration">The left pool lifetime, or zero for an ordinary key.</param>
/// <param name="RightGeneration">The right pool lifetime, or zero for an ordinary key.</param>
[WireRecord(Check = nameof(CheckGenerations))]
public readonly partial record struct WorldRuleLatchEntry([WireSent(Cap = WireLimits.MaxStringBytes)] string Rule, [WireSent(Cap = WireLimits.MaxStringBytes)] string Key,
    [WireSent] int Left, [WireSent] int Right, [WireSent] bool Held, [WireSent] long LeftGeneration = 0, [WireSent] long RightGeneration = 0) {
    private static void CheckGenerations(ref WireReader reader, in WorldRuleLatchEntry entry) {
        if ((entry.LeftGeneration < 0) || (entry.RightGeneration < 0)) {
            reader.Fail(detail: $"rule latch '{entry.Rule}' carries a negative pool generation", refusal: WireRefusal.PayloadMalformed);
        }
    }
}
/// <summary>One rule group's progress on the wire.</summary>
/// <param name="Group">The group's name.</param>
/// <param name="Step">The pass count for a fixpoint group, or the step cursor for a staged one.</param>
/// <param name="Running">Whether the group is open.</param>
/// <param name="Breached">Whether the group stopped on its pass ceiling.</param>
[WireRecord]
public readonly partial record struct WorldRuleGroupEntry([WireSent(Cap = WireLimits.MaxStringBytes)] string Group, [WireSent] int Step, [WireSent] bool Running, [WireSent] bool Breached);
/// <summary>One named machine binding's on-change memo on the wire. The memo decides whether the next tick pokes the
/// machine or mirrors its memory, so it is simulation state even though no hash folds it.</summary>
/// <param name="Machine">The instance name.</param>
/// <param name="Binding">The binding name within the instance.</param>
/// <param name="State">The binding's last outcome: the instance generation it belongs to, its availability, the last
/// value it transferred, and the provider's reason.</param>
[WireRecord]
public readonly partial record struct WorldMachineBindingEntry(
    [WireSent(Cap = WireLimits.MaxStringBytes), WireCheck(typeof(WireRecordSupport), nameof(WireRecordSupport.IsNonEmpty))] string Machine,
    [WireSent(Cap = WireLimits.MaxStringBytes), WireCheck(typeof(WireRecordSupport), nameof(WireRecordSupport.IsNonEmpty))] string Binding,
    [WireSent] WorldMachineBindingState State);
/// <summary>This server's own checkpointed fields — journal, base/definition documents, buffered pending ops,
/// step clock, the arena's full interned-key ledger, rule-edge latches, rule-group progress, per-binding
/// decisions, and each named machine binding's on-change memo, ordered by machine then binding name. The ledger
/// includes names no current cell references because they still consume the arena's bounded key namespace. Every
/// other subsystem's own section lives beside this one on <see cref="WorldAuthorityCheckpoint"/>.</summary>
/// <remarks>The collections the authority grows at run time (the journal, buffered inputs and ops, latches and
/// decisions) are bounded by the server section's byte budget, which every element takes at least a byte of
/// (<see cref="WorldAuthorityCheckpointCodec.MaxServerSectionElements"/>).</remarks>
[WireRecord(Check = nameof(CheckBindingOrder))]
public sealed partial record WorldServerCheckpoint(
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxSectionBytes)] byte[] DefinitionJson,
    [WireLocal("written once by the server section's own frame, behind a flag, only when it differs from DefinitionJson")] byte[] BaseDefinitionJson,
    [WireSent] WorldBaseOrigin BaseOrigin,
    [WireSent] ArenaSnapshot Arena,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldJournalEntry> Journal,
    [WireSent] ulong LastCompletedTick,
    [WireSent] ulong LastCompletedEngineTicks,
    [WireSent] ulong LastStepTicks,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<IntentSubmission> Intents,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldRoutedInput> RoutedInputs,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldFederatedIntentCheckpoint> FederatedInputs,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldPendingOpCheckpoint> Pending,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldRuleLatchEntry> RuleGateHeld,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldRuleLatchEntry> InteractionGateHeld,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldRuleGroupEntry> RuleGroups,
    [WireSent] WorldDocumentSubmissionReceipt? LastDocumentReceipt,
    [WireSent] int SolidRevision,
    [WireSent] ulong? MusicClockElapsedTicks,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldDecisionCheckpoint> Decisions,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldMachineBindingEntry> MachineBindings,
    [WireSent] ArenaUndoSnapshot? Undo = null,
    [WireSent] WorldInputRuntimeCheckpoint? Input = null,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxServerSectionElements)] IReadOnlyList<WorldScopedReplayCheckpoint>? ScopedReplays = null,
    [WireSent] WorldDrawPositions? DrawPositions = null,
    [WireSent] WorldDrawPositions? BaseDrawPositions = null,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? AuthorityIdentity = null,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxSectionBytes)] byte[]? SourceRevisionPatch = null,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? SourceContentHash = null
) {
    /// <summary>Serializes a document into the form <see cref="DefinitionJson"/> and <see cref="BaseDefinitionJson"/>
    /// hold: the compact canonical bytes, the form a compiled world stores and a definition travels in. Every writer
    /// of those fields goes through here, so a base byte-identical to the live document is still written once.</summary>
    /// <param name="definition">The document to serialize.</param>
    /// <returns>The compact canonical UTF-8 bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static byte[] DocumentBytes(WorldDefinition definition) => WorldDefinitionSerialization.SerializeCompact(definition: definition);

    // One encoding per memo: strictly ascending by machine, then binding, so equal servers write equal bytes and a
    // repeated binding cannot name two outcomes.
    private static void CheckBindingOrder(ref WireReader reader, in WorldServerCheckpoint section) {
        var bindings = section.MachineBindings;

        for (var index = 1; (!reader.Failed && (index < bindings.Count)); index++) {
            if (WorldServer.CompareBindingOrder(left: bindings[(index - 1)], right: bindings[index]) >= 0) {
                reader.Fail(detail: $"server machine binding '{bindings[index].Machine}.{bindings[index].Binding}' is out of binding order", refusal: WireRefusal.PayloadMalformed);
            }
        }
    }
}
