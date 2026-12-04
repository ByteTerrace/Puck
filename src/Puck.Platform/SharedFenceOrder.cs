namespace Puck.Platform;

/// <summary>How a producer orders its writes into a ring's targets before a consumer's reads.</summary>
/// <param name="SharedFence">Whether the producer, on another device, signals the consumer's shared fence after each
/// write, so the consumer waits on the GPU; <see langword="false"/> when it completes each write on the CPU before
/// publishing, or shares the consumer's queue.</param>
/// <param name="Reason">Why the producer waits on the CPU (the device's refusal of the fence, or no fence offered);
/// empty when it signals the fence or shares the queue, and before it has opened the targets.</param>
/// <param name="SameQueue">Whether the producer submits its writes to the consumer's own queue ahead of the reads,
/// which the queue's submission order and the producer's barriers order with no fence.</param>
public readonly record struct SharedFenceOrder(bool SharedFence, string Reason, bool SameQueue = false) {
    /// <summary>Gets the order of a producer that has not opened its targets yet.</summary>
    public static SharedFenceOrder Pending => new(
        Reason: "",
        SharedFence: false
    );
    /// <summary>Gets the order of a producer that submits to the consumer's own queue.</summary>
    public static SharedFenceOrder Queue => new(
        Reason: "",
        SameQueue: true,
        SharedFence: false
    );

    /// <summary>Describes the order as <c>fence</c>, <c>queue</c>, <c>cpu-wait (reason)</c>, or <c>pending</c>.</summary>
    /// <returns>The description.</returns>
    public override string ToString() => (SharedFence
        ? "fence"
        : (SameQueue
            ? "queue"
            : ((Reason.Length == 0)
                ? "pending"
                : $"cpu-wait ({Reason})")));
}
