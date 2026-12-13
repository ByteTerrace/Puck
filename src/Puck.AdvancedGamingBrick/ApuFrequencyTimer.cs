namespace Puck.AdvancedGamingBrick;

// The PSG timers reload on reaching zero. A write may have changed the next period while leaving
// the current countdown intact, so only the clocks after the first expiry use the new period.
internal static class ApuFrequencyTimer {
    internal static int Reload(ref int timer, int period) {
        var elapsed = -timer;

        if (elapsed < period) {
            timer += period;
            return 1;
        }

        var (whole, remainder) = Math.DivRem(left: elapsed, right: period);

        timer = (period - remainder);
        return (whole + 1);
    }
}
