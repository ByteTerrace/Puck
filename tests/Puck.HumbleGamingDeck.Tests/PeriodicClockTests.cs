using Puck.HumbleGamingDeck.Forge;
using Puck.Machines;

namespace Puck.HumbleGamingDeck.Tests;

public sealed class PeriodicClockTests {
    [Fact]
    public void SilentNoiseRunsMatchIndividualShiftsAcrossTapChanges() {
        var batched = new HgdApu();
        var stepped = new HgdApu();
        var actual = new StateWriter();
        var expected = new StateWriter();

        foreach (var mode in ((ReadOnlySpan<byte>)[0, 0x80, 1, 0x82, 3, 0x80, 0])) {
            batched.WriteRegister(address: 0x400E, value: mode);
            stepped.WriteRegister(address: 0x400E, value: mode);
            foreach (var count in ((ReadOnlySpan<int>)[1, 3, 35, 36, 37, 55, 56, 57, 427, 428, 429, 17491])) {
                for (var i = 0; (i < count); ++i) {
                    batched.StepCpuCycle();
                    // An unused register has no channel effect but cancels the agreement to count
                    // quietly, so the reference clocks the ordinary single-step feedback circuit.
                    stepped.WriteRegister(address: 0x4009, value: 0);
                    stepped.StepCpuCycle();
                }
                actual.Reset();
                expected.Reset();
                batched.SaveState(writer: actual);
                stepped.SaveState(writer: expected);
                Assert.True(condition: expected.WrittenSpan.SequenceEqual(other: actual.WrittenSpan));
            }
        }
    }

    [Fact]
    public void BoardSeesExactlyTheEdgesBeforeEachDeadline() {
        var board = new CountingBoard();

        for (var phase = 0UL; (phase < 24); ++phase) {
            board.ResumeM2(masterHalfTick: phase);
            var start = phase;

            foreach (var length in ((ReadOnlySpan<ulong>)[1, 8, 9, 10, 23, 24, 25, 47, 48, 49, 10001])) {
                var rises = 0UL;
                var falls = 0UL;
                var fallFirst = false;

                for (var tick = start; (tick < (start + length)); ++tick) {
                    if ((tick % 24) == 9) {
                        ++rises;
                    } else if ((tick % 24) == 0) {
                        fallFirst |= (rises == 0);
                        ++falls;
                    }
                }

                start += length;
                board.CatchUpM2(masterHalfTick: start);
                Assert.Equal(expected: rises, actual: board.Rises);
                Assert.Equal(expected: falls, actual: board.Falls);
                if ((rises + falls) != 0) {
                    Assert.Equal(expected: fallFirst, actual: board.FallFirst);
                }
            }
        }
    }

    private sealed class CountingBoard() : HgdBoard(cartridge: HgdCartridge.Load(image: DeckTestCartridges.ColourBars())) {
        public ulong Rises { get; private set; }
        public ulong Falls { get; private set; }
        public bool FallFirst { get; private set; }
        public override bool Irq => false;
        public override bool TimesOnEdges => true;

        protected override void AdvanceM2(ulong rises, ulong falls, bool fallFirst) {
            Rises = rises;
            Falls = falls;
            FallFirst = fallFirst;
        }
        public override byte CpuPeek(ushort address, byte openBus) => openBus;
        public override void CpuWrite(ushort address, byte value) { }
        public override void ObservePpuAddress(ushort address, ulong masterTick) { }
        public override void SaveState(StateWriter writer) { }
        public override void LoadState(StateReader reader) { }
    }
}
