using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Tests;

/// <summary>
/// Laws for <see cref="ReleaseGate"/>, the lock-free gate every device creation enters: a close refuses every later
/// entry at once, nested ones included, and returns only once every holder inside has left; and a hold left twice is
/// refused.
/// </summary>
public sealed class ReleaseGateLawTests {
    private static ReleaseGate Gate(bool open) => new(open: open, reason: new WaitReason(Subsystem: "test", WaitsFor: "the holders"));

    [Fact]
    public void ACloseRefusesNewHoldersAtOnceAndReturnsOnlyAfterTheLastHolderLeaves() {
        var gate = Gate(open: true);

        Assert.True(condition: gate.TryEnter(hold: out var outer));
        Assert.True(condition: gate.TryEnter(hold: out var inner));

        var closer = new Thread(start: gate.Close);

        closer.Start();
        SpinWait.SpinUntil(condition: () => !gate.IsOpen);

        // A holder entering a closing gate, nested inside a standing hold, is refused rather than waiting.
        Assert.False(condition: gate.TryEnter(hold: out _));
        inner.Dispose();
        Assert.True(condition: closer.IsAlive);
        Assert.Equal(actual: gate.Holders, expected: 1);

        outer.Dispose();
        Assert.True(condition: closer.Join(timeout: TimeSpan.FromSeconds(30)));
        Assert.Equal(actual: gate.Holders, expected: 0);

        gate.Open();
        Assert.True(condition: gate.TryEnter(hold: out var reopened));
        reopened.Dispose();
    }
    [Fact]
    public void AClosedGateRefusesUntilOpenedAndAHoldLeftTwiceIsRefused() {
        var gate = Gate(open: false);

        Assert.False(condition: gate.TryEnter(hold: out var refused));
        refused.Dispose();
        gate.Open();
        Assert.True(condition: gate.TryEnter(hold: out var hold));
        hold.Dispose();
        _ = Assert.Throws<InvalidOperationException>(testCode: hold.Dispose);
    }
}
