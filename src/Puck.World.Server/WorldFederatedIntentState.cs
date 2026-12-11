using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One federated entity slot's replicated device image and the stream lease that owns it.</summary>
/// <param name="LeaseId">The server-minted stream lease; an older socket's teardown can never clear a replacement
/// socket's state after a reconnect.</param>
/// <param name="Principal">The authenticated principal driving the slot.</param>
/// <param name="Submission">The accepted held image, with transient events and relative displacement consumed.</param>
/// <param name="Active">Whether the slot currently holds a live stream.</param>
/// <param name="Pending">Ordered, owned packets awaiting the interval that admits them: each packet's
/// <see cref="IntentSubmission.Tick"/> is the tick it arrived for, and its batch's tick the one its sender stamped it for,
/// on which it is admitted (<c>WorldTick.ApplyFederatedIntents</c>).</param>
public readonly record struct WorldFederatedIntentState(long LeaseId, Principal Principal, IntentSubmission? Submission, bool Active,
    ReadOnlyMemory<IntentSubmission> Pending = default) {
    /// <summary>The most packets one slot queues: a delivery delayed and then bunched by a loaded host or a wide-area link
    /// is held and admitted over the ticks after it, so the bound is a sender this far behind (about half a minute at
    /// thirty ticks a second), past which its episode is cancelled. Checkpoints and their wire refuse a longer queue.</summary>
    public const int MaximumPending = 1024;
}
/// <summary>Replay/checkpoint state for one federated owner. Socket lease identities remain transport-local.</summary>
[WireRecord]
public readonly partial record struct WorldFederatedIntentCheckpoint([WireSent] int Index, [WireSent] Principal Principal, [WireSent] IntentSubmission? Submission,
    [WireSent(Cap = WorldFederatedIntentState.MaximumPending)] ReadOnlyMemory<IntentSubmission> Pending);
