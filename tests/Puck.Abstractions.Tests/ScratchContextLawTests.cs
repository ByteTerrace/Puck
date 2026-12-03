using Puck.Abstractions.Memory;

namespace Puck.Abstractions.Tests;

public sealed class ScratchContextLawTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReturnedLeaseCannotReadOrWriteTheNextBorrow(bool reset) {
        var scratch = new ScratchContext();
        var first = scratch.Rent<int>(length: 2);
        first.Span[0] = 71;
        if (reset) { scratch.Reset(); } else { first.Dispose(); }

        using var second = scratch.Rent<int>(length: 2);
        Assert.Equal(expected: 0, actual: second.Span[0]);
        second.Span[0] = 23;

        try {
            first.Span[0] = 99;
            Assert.Fail(message: "A returned lease could write the buffer after it was rented again.");
        } catch (ObjectDisposedException) {
            Assert.Equal(expected: 23, actual: second.Span[0]);
        }
    }
}
