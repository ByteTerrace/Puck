namespace Puck.Hosting;

/// <summary>What a host waits for before it can show what it hosts, in the words its player reads on the wait screen:
/// the activity, how far it has come when that can be known, and whether the work is one a first start on a device does
/// and a later start reuses (compiled shaders, baked shapes). A render root describes its wait
/// (<see cref="IRenderRoot.DescribeWait"/>) only while it has nothing current to show.</summary>
/// <param name="Activity">The activity, a short sentence a player understands, such as <c>Preparing shaders for this
/// device</c>.</param>
/// <param name="Done">How many of <paramref name="Total"/> steps are done.</param>
/// <param name="Total">How many steps the activity takes, or zero when that cannot be known.</param>
/// <param name="FirstStartWork">Whether the activity is work a first start on a device does and a later start reuses.</param>
public readonly record struct HostWait(string Activity, int Done = 0, int Total = 0, bool FirstStartWork = false) {
    /// <summary>Gets the wait of a host that knows nothing more than that it is loading.</summary>
    public static HostWait Loading { get; } = new(Activity: "Loading");

    /// <summary>Gets how far the activity has come, from zero to one, or <see langword="null"/> when that cannot be
    /// known.</summary>
    public double? Progress => ((Total > 0)
        ? Math.Clamp(value: (((double)Done) / Total), min: 0d, max: 1d)
        : null);
}
