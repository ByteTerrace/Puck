using Puck.Commands;
using Puck.Input;
using Puck.Platform.Linux.Gamepad;
using Puck.Platform.Linux.Hid;

namespace Puck.Platform.Linux;

/// <summary>Constructs the Linux gamepad manager over the <c>hidraw</c> and evdev transports.</summary>
public static class LinuxInputTransports {
    /// <summary>Creates a <see cref="GamepadManager"/> whose HID source reads the controllers the engine has a parser for and
    /// whose acquisition source reads the rest, and Steam's virtual pads, through evdev. One directory decides between
    /// them.</summary>
    /// <param name="clock">The input clock the manager's coalescer stamps snapshots against.</param>
    /// <param name="diagnostics">The diagnostics sink for acquisition and enumeration failures.</param>
    /// <returns>The constructed gamepad manager.</returns>
    public static GamepadManager CreateGamepadManager(IInputClock clock, Action<string> diagnostics) {
        var system = new LinuxGamepadSystem(timeProvider: TimeProvider.System);

        return CreateGamepadManager(
            clock: clock,
            diagnostics: diagnostics,
            steam: SteamInputEnvironment.Read(
                file: system.ReadText,
                variable: Environment.GetEnvironmentVariable
            ),
            system: system,
            time: TimeProvider.System
        );
    }

    /// <summary>Creates the manager over a given system.</summary>
    internal static GamepadManager CreateGamepadManager(IInputClock clock, Action<string> diagnostics, ILinuxGamepadSystem system, SteamInputEnvironment steam, TimeProvider time) {
        var directory = new LinuxGamepadDirectory(
            diagnostics: diagnostics,
            steam: steam,
            system: system,
            time: time
        );

        return new GamepadManager(
            acquisitionSource: new EvdevGamepadSource(
                clock: clock,
                diagnostics: diagnostics,
                directory: directory,
                system: system,
                time: time
            ),
            clock: clock,
            diagnostics: diagnostics,
            hidSource: new LinuxHidDeviceSource(directory: directory)
        );
    }
}
