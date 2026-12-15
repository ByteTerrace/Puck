namespace Puck.SdfVm;

public sealed partial class SdfResidencySelector {
    // Shorten both opaque and glass stationary storage on the small device budget. The view's sampling density
    // and the weight a moving surface gathers are independent of how the stationary sum is stored.
    internal bool CompactTemporalHistory => DeviceLimitBytes is > 0 and <= (4608L << 20);
}
