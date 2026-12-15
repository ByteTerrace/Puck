namespace Puck.SdfVm;

public sealed partial class SdfResidencySelector {
    // A small device bar needs both the shorter opaque and glass stationary storage and the return of target
    // space above a newly lowered ceiling. Dynamic changes to the grid inside that ceiling still cost no rebuild.
    internal bool CompactDeviceTargets => DeviceLimitBytes is > 0 and <= (4608L << 20);
}
