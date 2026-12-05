using Puck.Commands;
using Puck.Input;
using Puck.Platform.Linux.Hid;

namespace Puck.Platform.Linux;

/// <summary>Constructs the Linux gamepad manager over the <c>hidraw</c> transport.</summary>
public static class LinuxInputTransports {
    /// <summary>Creates a <see cref="GamepadManager"/> wired to <see cref="LinuxHidDeviceSource"/>. Xbox pads, which
    /// Linux drives through <c>xpad</c> rather than HID, have no acquisition source here.</summary>
    /// <param name="clock">The input clock the manager's coalescer stamps snapshots against.</param>
    /// <param name="diagnostics">The diagnostics sink for acquisition and enumeration failures.</param>
    /// <returns>The constructed gamepad manager.</returns>
    public static GamepadManager CreateGamepadManager(IInputClock clock, Action<string> diagnostics) => new(
        clock: clock,
        diagnostics: diagnostics,
        hidSource: new LinuxHidDeviceSource()
    );
}
